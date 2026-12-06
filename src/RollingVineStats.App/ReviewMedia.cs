using System.IO;
using System.Text.Json;
using Microsoft.Web.WebView2.Core;

namespace RollingVineStats.App;

/// <summary>
/// Photos and videos for a review: chosen in the app's review form, copied into "Review media\{ASIN}" in the data
/// folder (if that setting is on), and handed to the upload fields on Amazon's review page when the form is filled.
/// Web pages can't be given files by script; the browser's DevTools protocol (DOM.setFileInputFiles) can, exactly
/// as if the files had been picked in the page's own file dialog.
/// </summary>
public static class ReviewMedia
{
    public const string FolderName = "Review media";

    public const string PickerFilter =
        "Photos and videos|*.jpg;*.jpeg;*.png;*.gif;*.webp;*.heic;*.bmp;*.mp4;*.mov;*.m4v;*.avi;*.wmv;*.webm;*.mkv|All files|*.*";

    private static readonly HashSet<string> PhotoExtensions =
        new(StringComparer.OrdinalIgnoreCase) { ".jpg", ".jpeg", ".png", ".gif", ".webp", ".heic", ".bmp" };

    public static bool IsPhoto(string path) => PhotoExtensions.Contains(Path.GetExtension(path));

    public static string MediaFolder(string dataFolder, string asin) => Path.Combine(dataFolder, FolderName, asin.ToUpperInvariant());

    /// <summary>The saved photos and videos for an item (empty if none).</summary>
    public static IReadOnlyList<string> SavedFiles(string dataFolder, string asin)
    {
        var dir = MediaFolder(dataFolder, asin);
        return Directory.Exists(dir) ? Directory.GetFiles(dir).OrderBy(f => f, StringComparer.OrdinalIgnoreCase).ToList() : [];
    }

    /// <summary>"2 photos and 1 video"</summary>
    public static string Describe(IEnumerable<string> files)
    {
        var list = files.ToList();
        var photos = list.Count(IsPhoto);
        var videos = list.Count - photos;
        return string.Join(" and ", new[]
        {
            photos > 0 ? $"{photos} photo{(photos == 1 ? "" : "s")}" : null,
            videos > 0 ? $"{videos} video{(videos == 1 ? "" : "s")}" : null,
        }.OfType<string>());
    }

    /// <summary>
    /// Copies files into the item's media folder. A file already there with the same name and size is skipped;
    /// a different file with the same name gets " (2)" added. Returns how many failed. Slow for big videos: run off the UI thread.
    /// </summary>
    public static int SaveCopies(string dataFolder, string asin, IEnumerable<string> files)
    {
        var folder = MediaFolder(dataFolder, asin);
        var failed = 0;
        foreach (var file in files)
        {
            try
            {
                Directory.CreateDirectory(folder);
                var target = Path.Combine(folder, Path.GetFileName(file));
                if (File.Exists(target) && new FileInfo(target).Length == new FileInfo(file).Length) continue;
                for (var n = 2; File.Exists(target); n++)
                    target = Path.Combine(folder, $"{Path.GetFileNameWithoutExtension(file)} ({n}){Path.GetExtension(file)}");
                File.Copy(file, target);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                failed++;
            }
        }
        return failed;
    }

    public sealed record AttachResult(IReadOnlyList<string> Attached, IReadOnlyList<string> NotAttached);

    // Finds the page's file upload fields, including ones inside shadow DOM, and remembers them for the next step.
    private const string FindInputsScript = """
        (() => {
          const found = [];
          const walk = root => {
            root.querySelectorAll('input[type=file]').forEach(i => found.push(i));
            root.querySelectorAll('*').forEach(e => { if (e.shadowRoot) walk(e.shadowRoot); });
          };
          walk(document);
          window.__rvsFileInputs = found;
          return JSON.stringify(found.map(i => ({ accept: (i.accept || '').toLowerCase(), multiple: i.multiple, disabled: i.disabled })));
        })()
        """;

    /// <summary>
    /// Hands the files to the upload fields on the page: photos to a field that takes images, videos to one that takes
    /// video (a field with no restriction takes either). Fields that take one file at a time get them one by one.
    /// Never throws; files that couldn't be attached are listed so the user can add them on the page.
    /// </summary>
    public static async Task<AttachResult> AttachToPageAsync(CoreWebView2 core, IReadOnlyList<string> files)
    {
        var attached = new List<string>();
        try
        {
            var inputs = await FindInputsAsync(core);
            foreach (var group in files.GroupBy(IsPhoto))
            {
                var kind = group.Key ? "image" : "video";
                var index = Pick(inputs, kind, group.Key ? PhotoExtensions : null);
                if (index is null) continue;
                var (multiple, list) = (inputs[index.Value].Multiple, group.ToList());
                foreach (var batch in multiple ? [list] : list.Select(f => new List<string> { f }))
                {
                    if (!await SetFilesAsync(core, index.Value, batch)) break;
                    attached.AddRange(batch);
                    if (!multiple) await Task.Delay(1500); // let the page take each file before the next
                }
            }
        }
        catch (Exception)
        {
            // fall through: whatever wasn't attached is reported
        }
        return new AttachResult(attached, files.Except(attached).ToList());
    }

    private sealed record InputInfo(string Accept, bool Multiple, bool Disabled);

    private static async Task<List<InputInfo>> FindInputsAsync(CoreWebView2 core)
    {
        var json = await Evaluate(core, FindInputsScript, byValue: true);
        using var doc = JsonDocument.Parse(json);
        var value = doc.RootElement.GetProperty("result").GetProperty("value").GetString() ?? "[]";
        return JsonSerializer.Deserialize<List<InputInfo>>(value, new JsonSerializerOptions { PropertyNameCaseInsensitive = true }) ?? [];
    }

    private static int? Pick(List<InputInfo> inputs, string kind, HashSet<string>? photoExtensions)
    {
        bool Takes(InputInfo i) =>
            i.Accept.Contains(kind + "/") ||
            (photoExtensions is not null
                ? photoExtensions.Any(x => i.Accept.Contains(x))
                : new[] { ".mp4", ".mov", ".webm" }.Any(x => i.Accept.Contains(x)));
        var usable = inputs.Select((i, n) => (i, n)).Where(x => !x.i.Disabled).ToList();
        foreach (var (i, n) in usable) if (Takes(i)) return n;
        foreach (var (i, n) in usable) if (i.Accept.Length == 0) return n;
        return null;
    }

    private static async Task<bool> SetFilesAsync(CoreWebView2 core, int index, List<string> files)
    {
        try
        {
            var json = await Evaluate(core, $"window.__rvsFileInputs[{index}]", byValue: false);
            using var doc = JsonDocument.Parse(json);
            var objectId = doc.RootElement.GetProperty("result").GetProperty("objectId").GetString();
            await core.CallDevToolsProtocolMethodAsync("DOM.setFileInputFiles", JsonSerializer.Serialize(new { files, objectId }));
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }

    private static Task<string> Evaluate(CoreWebView2 core, string expression, bool byValue) =>
        core.CallDevToolsProtocolMethodAsync("Runtime.evaluate", JsonSerializer.Serialize(new { expression, returnByValue = byValue }));
}
