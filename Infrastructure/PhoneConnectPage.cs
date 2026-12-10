namespace Insgram_Manager.Infrastructure;

/// <summary>The only page a phone can see before it is connected. It stands alone, so nothing else has to be open to it.</summary>
public static class PhoneConnectPage
{
    public static string Create(bool isWrong) => $$"""
        <!DOCTYPE html>
        <html lang="en">
        <head>
            <meta charset="utf-8" />
            <meta name="viewport" content="width=device-width, initial-scale=1" />
            <title>Connect this phone</title>
            <style>
                * { box-sizing: border-box; }
                body { display: grid; place-items: center; min-height: 100vh; margin: 0; padding: 20px; color: #211a29; font: 16px/1.5 system-ui, sans-serif;
                       background: radial-gradient(at 15% 10%, #dd2a7b 0, transparent 55%), radial-gradient(at 90% 85%, #f58529 0, transparent 50%), #4b1f78; }
                main { width: 100%; max-width: 380px; padding: 28px 24px; background: #fff; border-radius: 20px; box-shadow: 0 24px 60px rgb(20 5 35 / .35); }
                h1 { margin: 0 0 6px; font-size: 24px; }
                p { margin: 0 0 18px; color: #665c72; }
                .wrong { padding: 10px 14px; color: #9c1f2b; background: #fdecee; border-radius: 10px; }
                input { width: 100%; height: 60px; text-align: center; font-size: 30px; letter-spacing: 8px; border: 1px solid #cfc6d9; border-radius: 12px; }
                input:focus { border-color: #7a3db0; outline: 3px solid #f2e9fa; }
                button { width: 100%; height: 52px; margin-top: 14px; color: #fff; font: 600 16px system-ui, sans-serif; background: #7a3db0; border: 0; border-radius: 12px; }
            </style>
        </head>
        <body>
            <main>
                <h1>Connect this phone</h1>
                <p>On the computer, open "Use on my phone" and press "Get a code". Type it here once.</p>
                {{(isWrong ? "<p class=\"wrong\" role=\"alert\">This code is wrong or too old. Get a new one on the computer.</p>" : string.Empty)}}
                <form method="post" action="/connect">
                    <input name="code" aria-label="Code" inputmode="numeric" autocomplete="one-time-code" maxlength="6" pattern="[0-9]{6}" placeholder="000000" required autofocus />
                    <button>Connect</button>
                </form>
            </main>
        </body>
        </html>
        """;
}
