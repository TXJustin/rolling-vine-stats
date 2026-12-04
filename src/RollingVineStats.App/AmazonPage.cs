using System.Text.Json;
using System.Text.RegularExpressions;

namespace RollingVineStats.App;

/// <summary>
/// Everything that knows about Amazon's web pages: URLs and the JavaScript run inside the review page.
/// If Amazon changes its review page, this is the file to update. The selectors start with the ones from
/// the Text Blaze snippet that was in use, and fall back to more general searches.
/// </summary>
internal static partial class AmazonPage
{
    public const string VineReviewsUrl = "https://www.amazon.com/vine/vine-reviews";

    public static string ReviewUrl(string asin) =>
        $"https://www.amazon.com/review/create-review?encoding=UTF&channel=vine-portal&asin={Uri.EscapeDataString(asin)}";

    public static string ProductUrl(string asin) => $"https://www.amazon.com/dp/{Uri.EscapeDataString(asin)}";

    [GeneratedRegex(@"/(?:dp|gp/product)/([A-Z0-9]{10})", RegexOptions.IgnoreCase)]
    private static partial Regex ProductPath();

    /// <summary>The ASIN when <paramref name="url"/> is an Amazon product page, otherwise null.</summary>
    public static string? ProductAsin(string? url)
    {
        if (url is null) return null;
        var m = ProductPath().Match(url);
        return m.Success ? m.Groups[1].Value.ToUpperInvariant() : null;
    }

    [GeneratedRegex(@"[?&]asin=([A-Z0-9]{10})", RegexOptions.IgnoreCase)]
    private static partial Regex AsinParam();

    /// <summary>The ASIN when <paramref name="url"/> is an Amazon review page, otherwise null.</summary>
    public static string? ReviewAsin(string? url)
    {
        if (url is null || !url.Contains("amazon.", StringComparison.OrdinalIgnoreCase)
                        || !url.Contains("review", StringComparison.OrdinalIgnoreCase)) return null;
        var m = AsinParam().Match(url);
        return m.Success ? m.Groups[1].Value.ToUpperInvariant() : null;
    }

    /// <summary>Returns {"productName": "..."} read from the review page.</summary>
    public const string ReadProductScript = """
        (() => {
          const el = document.querySelector('.in-context-ryp__product-name')
                  || document.querySelector('[class*="product-name" i], [data-hook*="product-title" i], #productTitle');
          return { productName: el ? el.innerText.trim() : null };
        })()
        """;

    /// <summary>Script that fills the star rating, title and review on the review page. Returns what it managed.</summary>
    public static string FillScript(int? stars, string title, string body) =>
        FillTemplate.Replace("__ARGS__",
            $"{JsonSerializer.Serialize(stars)}, {JsonSerializer.Serialize(title)}, {JsonSerializer.Serialize(body)}");

    private const string FillTemplate = """
        ((stars, title, body) => {
          const out = { stars: false, title: false, body: false, notes: [] };
          const visible = e => !!(e && (e.offsetWidth || e.offsetHeight || e.getClientRects().length));
          const describe = e => [e.id, e.getAttribute('name'), e.getAttribute('placeholder'),
                                 e.getAttribute('aria-label'), String(e.className || '')].join(' ');

          // Put text into a field the way typing would, so the page's own scripts notice it.
          const setText = (el, value) => {
            el.focus();
            let ok = false;
            try {
              if (el.isContentEditable) {
                document.execCommand('selectAll', false, null);
              } else {
                el.select();
              }
              ok = document.execCommand('insertText', false, value);
            } catch (e) { ok = false; }
            const current = el.isContentEditable ? el.innerText : el.value;
            if (!ok || current.replace(/\r/g, '') !== value.replace(/\r/g, '')) {
              if (el.isContentEditable) {
                el.innerText = value;
              } else {
                const proto = el.tagName === 'TEXTAREA' ? HTMLTextAreaElement.prototype : HTMLInputElement.prototype;
                Object.getOwnPropertyDescriptor(proto, 'value').set.call(el, value);
              }
              el.dispatchEvent(new Event('input', { bubbles: true }));
              el.dispatchEvent(new Event('change', { bubbles: true }));
            }
            el.dispatchEvent(new Event('blur', { bubbles: true }));
            return true;
          };

          // --- star rating
          if (stars) {
            let target = document.querySelector('.in-context-ryp__form-field--starRating-wrapper :nth-child(' + stars + ')');
            if (!target) {
              const re = new RegExp('^\\s*' + stars + '(\\.0)?\\s*(out of 5\\s*)?stars?\\b', 'i');
              target = [...document.querySelectorAll('[aria-label], [title], [data-rating], input[type=radio]')]
                .find(e => re.test(e.getAttribute('aria-label') || e.getAttribute('title') || '')
                        || e.getAttribute('data-rating') === String(stars)
                        || (e.type === 'radio' && /star|rating/i.test(e.name || '') && e.value === String(stars)));
            }
            if (target) { target.click(); out.stars = true; }
            else out.notes.push('Could not find the star rating on the page.');
          }

          // --- review text: the snippet typed it into the main text box, so use the largest visible one
          const boxes = [...document.querySelectorAll('textarea, [contenteditable="true"]')].filter(visible);
          const reviewBox = boxes.find(e => /review|comment|body/i.test(describe(e)) && !/title|headline/i.test(describe(e)))
                         || boxes.sort((a, b) => b.offsetWidth * b.offsetHeight - a.offsetWidth * a.offsetHeight)[0];
          if (body) {
            if (reviewBox) { setText(reviewBox, body); out.body = true; }
            else out.notes.push('Could not find the review text box.');
          }

          // --- title: a field named like a title/headline, else the text field after the review box (the snippet pressed Tab twice)
          if (title) {
            const fields = [...document.querySelectorAll('input[type=text], input:not([type]), textarea')]
              .filter(e => visible(e) && e !== reviewBox);
            let titleBox = fields.find(e => /title|headline/i.test(describe(e)));
            if (!titleBox && reviewBox) {
              titleBox = fields.find(e => reviewBox.compareDocumentPosition(e) & Node.DOCUMENT_POSITION_FOLLOWING)
                      || fields.reverse().find(e => reviewBox.compareDocumentPosition(e) & Node.DOCUMENT_POSITION_PRECEDING);
            }
            if (titleBox) { setText(titleBox, title); out.title = true; }
            else out.notes.push('Could not find the title box.');
          }
          if (reviewBox) reviewBox.scrollIntoView({ block: 'center' });
          return out;
        })(__ARGS__)
        """;

    /// <summary>
    /// Collects the structure of the page's form (element types, ids, classes, labels; never what's typed in them)
    /// so the fill script can be fixed if Amazon changes the page.
    /// </summary>
    public const string DiagnoseScript = """
        (() => {
          const pick = e => ({
            tag: e.tagName.toLowerCase(), id: e.id || null, name: e.getAttribute('name'), type: e.getAttribute('type'),
            cls: String(e.className && e.className.baseVal !== undefined ? e.className.baseVal : e.className || '').slice(0, 200),
            placeholder: e.getAttribute('placeholder'), aria: e.getAttribute('aria-label'), role: e.getAttribute('role'),
            visible: !!(e.offsetWidth || e.offsetHeight)
          });
          const w = document.querySelector('.in-context-ryp__form-field--starRating-wrapper');
          return {
            url: location.origin + location.pathname,
            pageTitle: document.title,
            productNameFound: !!document.querySelector('.in-context-ryp__product-name'),
            starWrapperHtml: w ? w.outerHTML.replace(/value="[^"]*"/g, '').slice(0, 6000) : null,
            fields: [...document.querySelectorAll('input, textarea, select, [contenteditable="true"], button, [role="radio"], [role="button"]')]
                      .slice(0, 300).map(pick),
            starLike: [...document.querySelectorAll('[class*="star" i], [aria-label*="star" i], [id*="star" i]')].slice(0, 80).map(pick)
          };
        })()
        """;
}
