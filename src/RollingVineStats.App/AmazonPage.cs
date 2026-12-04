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

    /// <summary>Vine account page; the itemized report year and format drop-downs are at the bottom.</summary>
    public static string AccountUrl =>
        Environment.GetEnvironmentVariable("RVS_ACCOUNT_URL") ?? "https://www.amazon.com/vine/account"; // override for testing

    /// <summary>True for Amazon's sign-in, two-step verification and similar pages.</summary>
    public static bool IsSignInPage(string? url) =>
        url is not null && url.Contains("amazon.", StringComparison.OrdinalIgnoreCase) &&
        (url.Contains("/ap/", StringComparison.OrdinalIgnoreCase) || url.Contains("signin", StringComparison.OrdinalIgnoreCase));

    // Shared helpers for the report scripts: find the year drop-down (options that are years) and the
    // format drop-down (an option mentioning XLSX/Excel), and fire the events a real choice would.
    private const string ReportHelpers = """
        const sels = () => [...document.querySelectorAll('select')];
        const yearSel = () => sels().find(s => [...s.options].filter(o => /^\s*(19|20)\d\d\s*$/.test(o.text)).length >= 1
                                               && ![...s.options].some(o => /xlsx|pdf/i.test(o.text)));
        const isXlsx = o => /xlsx|excel/i.test((o.text || o.textContent || '') + ' ' + (o.value || ''));
        const fmtSel = () => sels().find(s => [...s.options].some(isXlsx));
        const fire = el => { el.dispatchEvent(new Event('input', { bubbles: true }));
                             el.dispatchEvent(new Event('change', { bubbles: true })); };
        const menuButton = sel => {
          const box = sel.closest('.a-dropdown-container') || sel.parentElement;
          return box && box.querySelector('.a-button-dropdown, .a-dropdown-prompt, [data-action="a-dropdown-button"], .a-button-inner, .a-button');
        };
        const openLinks = () => [...document.querySelectorAll(
          '.a-popover:not(.a-popover-hidden) a, .a-popover:not(.a-popover-hidden) li, .a-dropdown-link, [role="option"]')]
          .filter(e => e.offsetWidth || e.offsetHeight);
        """;

    /// <summary>Chooses <paramref name="year"/> in the year drop-down. Returns {found, changed, years} or {error}.</summary>
    public static string SelectYearScript(int year) => """
        (() => {
        __HELPERS__
          const ys = yearSel();
          if (!ys) return { found: false };
          const years = [...ys.options].map(o => o.text.trim());
          const opt = [...ys.options].find(o => o.text.trim() === '__YEAR__');
          if (!opt) return { found: true, error: 'no-such-year', years };
          if (ys.value === opt.value) return { found: true, changed: false, years };
          ys.value = opt.value; fire(ys);
          return { found: true, changed: true, years };
        })()
        """.Replace("__HELPERS__", ReportHelpers).Replace("__YEAR__", year.ToString());

    /// <summary>Picks XLSX in the format drop-down. Returns {url} when the option is a link, else {changed} or {error}.</summary>
    public static string SelectXlsxScript => """
        (() => {
        __HELPERS__
          const fs = fmtSel();
          if (!fs) return { error: 'no-format-dropdown' };
          const x = [...fs.options].find(isXlsx);
          const v = x.value || '';
          if (/^(https?:)?\/\//i.test(v) || v.startsWith('/')) return { url: new URL(v, location.href).href };
          fs.value = x.value; fire(fs);
          return { changed: true };
        })()
        """.Replace("__HELPERS__", ReportHelpers);

    /// <summary>Second try, the way a person does it: open the drop-down (year or format) and click the entry.</summary>
    public static string OpenMenuScript(bool format) => """
        (() => {
        __HELPERS__
          const s = __FORMAT__ ? fmtSel() : yearSel();
          const b = s && menuButton(s);
          if (!b) return false;
          b.click(); return true;
        })()
        """.Replace("__HELPERS__", ReportHelpers).Replace("__FORMAT__", format ? "true" : "false");

    public static string ClickMenuEntryScript(string pattern) => """
        (() => {
        __HELPERS__
          const re = new RegExp(__PATTERN__, 'i');
          const link = openLinks().find(e => re.test((e.textContent || '').trim()));
          if (!link) return false;
          (link.querySelector('a') || link).click(); return true;
        })()
        """.Replace("__HELPERS__", ReportHelpers).Replace("__PATTERN__", JsonSerializer.Serialize(pattern));

    /// <summary>Structure of the account page's drop-downs (no personal data), saved when the download can't be automated.</summary>
    public const string AccountDiagnoseScript = """
        (() => {
          const pick = e => ({ tag: e.tagName.toLowerCase(), id: e.id || null, name: e.getAttribute('name'),
            cls: String(e.className || '').slice(0, 200), dataAction: e.getAttribute('data-action'),
            text: (e.tagName === 'SELECT' ? '' : (e.textContent || '').trim().slice(0, 60)),
            visible: !!(e.offsetWidth || e.offsetHeight) });
          return {
            url: location.origin + location.pathname, pageTitle: document.title,
            selects: [...document.querySelectorAll('select')].map(s => ({ ...pick(s),
              options: [...s.options].map(o => ({ text: o.text.trim().slice(0, 40), value: String(o.value).slice(0, 200) })),
              containerHtml: (s.closest('.a-dropdown-container') || s.parentElement).outerHTML.slice(0, 3000) })),
            dropdownParts: [...document.querySelectorAll('[class*="dropdown" i], [data-action*="dropdown" i]')].slice(0, 60).map(pick),
            popoverLinks: [...document.querySelectorAll('.a-popover a, .a-dropdown-link')].slice(0, 40).map(pick)
          };
        })()
        """;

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
