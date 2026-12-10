using System.Text.Json;
using System.Text.RegularExpressions;
using Insgram_Manager.Interfaces.Authentication;
using Microsoft.Playwright;

namespace Insgram_Manager.Automation.Instagram;

/// <summary>
/// Reads the open login step as a title, texts, boxes, choices and buttons, and passes the user's answers back to it.
/// It looks at the kind of each element instead of its words, so it works in every language.
/// </summary>
public static partial class LoginScreenReader
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    // Every element gets a number that stays on it, so an answer can never reach a different element after the page changes.
    private const string ReadScript = """
        () => {
          const clean = t => (t || '').replace(/\s+/g, ' ').trim();
          const visible = e => {
            const r = e.getBoundingClientRect(), s = getComputedStyle(e);
            return r.width > 1 && r.height > 1 && s.visibility !== 'hidden' && s.display !== 'none' && !e.closest('[aria-hidden="true"]');
          };
          const dialogs = [...document.querySelectorAll('[role=dialog]')].filter(visible);
          const root = dialogs.at(-1) || document.body;
          const find = q => [...root.querySelectorAll(q)].filter(e => visible(e) && !e.closest('footer, [role=contentinfo], nav, [role=navigation]'));
          const id = e => { if (!e.dataset.imId) { window.__imId = (window.__imId || 0) + 1; e.dataset.imId = window.__imId; } return +e.dataset.imId; };
          const byIds = v => clean((v || '').split(' ').map(i => document.getElementById(i)?.textContent || '').join(' '));
          const label = e => clean(e.getAttribute('aria-label')) || byIds(e.getAttribute('aria-labelledby')) || clean(e.labels?.[0]?.innerText)
            || clean(e.closest('label')?.innerText) || clean(e.getAttribute('placeholder'));
          // A choice has a name and an explanation on separate lines.
          const option = e => { const t = (e.closest('label') || e.labels?.[0])?.innerText; return t?.trim() ? t.split('\n').map(clean).filter(Boolean).join(' · ') : label(e) || near(e); };
          const near = e => { for (let p = e, i = 0; p && i < 5; p = p.parentElement, i++) { const t = clean(p.innerText); if (t) return t; } return ''; };
          const on = e => e.checked === true || e.getAttribute('aria-checked') === 'true';

          let fields = find('input, textarea').filter(e => !['checkbox', 'radio', 'submit', 'button', 'hidden', 'image', 'search', 'file'].includes(e.type));
          // A code split over one box per digit is one answer.
          if (fields.length > 3 && fields.every(e => e.maxLength === 1)) fields = fields.slice(0, 1);

          const radios = find('input[type=radio], [role=radio]').filter(e => !(e.matches('[role=radio]') && e.querySelector('input[type=radio]')));
          const checks = find('input[type=checkbox], [role=checkbox]').filter(e => !(e.matches('[role=checkbox]') && e.querySelector('input[type=checkbox]')));
          const buttons = find('button, [role=button], input[type=submit]').filter(e =>
            clean(e.innerText || e.value) && !e.querySelector('input, [role=radio], [role=checkbox]') && !e.closest('label') && !e.parentElement.closest('button, [role=button]'));

          const heading = find('h1, h2, [role=heading]').find(e => clean(e.innerText));
          const title = clean(heading?.innerText);

          const lines = [];
          const walker = document.createTreeWalker(root, NodeFilter.SHOW_TEXT);
          for (let n = walker.nextNode(); n && lines.length < 12; n = walker.nextNode()) {
            let e = n.parentElement;
            if (!clean(n.textContent) || !visible(e) || heading?.contains(e)
              || e.closest('button, [role=button], a, label, script, style, noscript, select, textarea, footer, [role=contentinfo], [role=radio], [role=checkbox], nav')) continue;
            while (e.parentElement && e !== root && getComputedStyle(e).display.startsWith('inline')) e = e.parentElement;
            const t = e === root || e.querySelector('button, [role=button], input') ? clean(n.textContent) : clean(e.innerText);
            if (t && t !== title && t.length < 400 && !lines.includes(t)) lines.push(t);
          }

          const frames = find('iframe').filter(e => { const r = e.getBoundingClientRect(); return r.width > 150 && r.height > 60; });
          const limit = document.documentElement.clientWidth / 2;

          return JSON.stringify({
            title, lines, hasPuzzle: frames.length > 0,
            fields: fields.map(e => ({ id: id(e), label: label(e), type: e.type === 'password' ? 'password' : 'text' })),
            choices: radios.map(e => ({ id: id(e), label: option(e), isOn: on(e) })),
            checks: checks.map(e => ({ id: id(e), label: label(e) || near(e), isOn: on(e) })),
            buttons: buttons.slice(0, 8).map(e => ({ id: id(e), label: clean(e.innerText || e.value), isPrimary: e.getBoundingClientRect().width > limit }))
          });
        }
        """;

    public static async Task<LoginScreen> ReadAsync(IPage page, bool withPicture)
    {
        var screen = JsonSerializer.Deserialize<LoginScreen>(await page.EvaluateAsync<string>(ReadScript), Json)!;
        screen = screen with { Buttons = MarkPrimary(screen.Buttons) };

        var captcha = page.Locator("img[src*='captcha' i]:visible").First;
        if (await captcha.CountAsync() > 0)
            screen = screen with { Captcha = ToUrl(await captcha.ScreenshotAsync(new() { Timeout = 5000 }), "png") };

        if (withPicture || !screen.CanBeDrawn)
        {
            var picture = await page.ScreenshotAsync(new() { FullPage = true, Type = ScreenshotType.Jpeg, Quality = 80 });
            screen = screen with { Picture = ToUrl(picture, "jpeg") };
        }

        return screen;
    }

    public static async Task ApplyAsync(IPage page, LoginInput input)
    {
        switch (input)
        {
            case LoginInput.Press press:
                foreach (var (id, text) in press.Answers)
                {
                    // Typing with the keyboard also fills codes that have one box per digit.
                    await Find(page, id).ClickAsync(new() { Timeout = 5000 });
                    await page.Keyboard.PressAsync("Control+A");
                    await page.Keyboard.TypeAsync(text);
                }

                if (press.ButtonId is { } button)
                    await ClickAsync(page, button);
                else
                    await page.Keyboard.PressAsync("Enter");
                break;

            case LoginInput.Pick pick:
                // The real box is often covered by a drawn one, so the mouse would not reach it.
                await Find(page, pick.ControlId).EvaluateAsync("e => e.click()", null, new() { Timeout = 5000 });
                break;

            case LoginInput.Click click:
                // The picture shows the whole page, also the part below the screen.
                var top = await page.EvaluateAsync<float>("y => { window.scrollTo(0, y - innerHeight / 2); return scrollY; }", click.Y);
                await page.Mouse.ClickAsync((float)click.X, (float)click.Y - top);
                break;

            case LoginInput.Type type:
                await page.Keyboard.TypeAsync(type.Text);
                await page.Keyboard.PressAsync("Enter");
                break;
        }
    }

    private static async Task ClickAsync(IPage page, int id)
    {
        var button = Find(page, id);

        // A button like Continue wakes up shortly after its box is filled.
        for (var i = 0; i < 15 && await button.GetAttributeAsync("aria-disabled", new() { Timeout = 5000 }) == "true"; i++)
            await page.WaitForTimeoutAsync(200);

        await button.ClickAsync(new() { Timeout = 5000 });
    }

    private static ILocator Find(IPage page, int id) => page.Locator($"[data-im-id='{id}']");

    /// <summary>Exactly one button leads forward. Its word is known in most cases, otherwise it is the first wide one.</summary>
    private static IReadOnlyList<LoginControl> MarkPrimary(IReadOnlyList<LoginControl> buttons)
    {
        var primary = buttons.FirstOrDefault(b => ForwardText().IsMatch(b.Label))
            ?? buttons.FirstOrDefault(b => b.IsPrimary)
            ?? buttons.FirstOrDefault();

        return [.. buttons.Select(b => b with { IsPrimary = b == primary })];
    }

    private static string ToUrl(byte[] picture, string type) => $"data:image/{type};base64,{Convert.ToBase64String(picture)}";

    [GeneratedRegex(@"^(Continue|Confirm|Submit|Next|Verify|Log ?in|متابعة|المتابعة|تأكيد|إرسال|التالي|استمرار|تسجيل الدخول)( .*)?$", RegexOptions.IgnoreCase)]
    private static partial Regex ForwardText();
}
