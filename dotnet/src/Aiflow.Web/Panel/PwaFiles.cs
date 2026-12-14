namespace Aiflow.Server.Panel;

/// <summary>
/// The files of the installed panel app that only the local panel serves (<c>SERVICE_WORKER</c>, <c>OFFLINE_PAGE</c>,
/// <c>offline_page</c> of <c>aiflow_pwa.py</c>): the service worker and the page "the service is not running" that it
/// shows when the service does not answer. The hub has neither: its page is not an installed app of a machine.
/// </summary>
public static class PwaFiles
{
    /// <summary>Navigations go to the network first; when the service does not answer, the cached offline page.</summary>
    public const string ServiceWorker = """
        const CACHE = "aiflow-v1";
        self.addEventListener("install", (e) => {
          e.waitUntil(caches.open(CACHE).then((c) => c.add("/offline.html")));
          self.skipWaiting();
        });
        self.addEventListener("activate", (e) => e.waitUntil(self.clients.claim()));
        self.addEventListener("fetch", (e) => {
          if (e.request.mode !== "navigate") return;
          e.respondWith(fetch(e.request).catch(() => caches.match("/offline.html")));
        });

        """;

    // The service worker caches the page once, so it has both languages: the one the panel remembered in localStorage
    // (aiflow.lang) is shown, without it the language of the service when the page was served.
    private const string OfflineTemplate = """
        <!doctype html>
        <html lang="__LANG__">
        <head>
        <meta charset="utf-8">
        <meta name="viewport" content="width=device-width, initial-scale=1">
        <title>aiflow</title>
        <style>
          body { margin: 0; min-height: 100vh; display: grid; place-items: center; background: #EDF0EC; color: #18211C;
                 font: 15px/1.5 "Mona Sans VF", "Inter Variable", -apple-system, BlinkMacSystemFont, "Segoe UI", "Noto Sans", Helvetica, Arial, sans-serif, "Apple Color Emoji", "Segoe UI Emoji"; }
          main { max-width: 460px; padding: 24px; }
          h1 { font-size: 22px; margin: 0 0 8px; }
          p { margin: 0 0 12px; color: #5B675F; }
          code { font-family: ui-monospace, SFMono-Regular, "SF Mono", Menlo, Consolas, "Liberation Mono", monospace;
                 background: #F7F8F5; border: 1px solid #CDD5CE; border-radius: 4px; padding: 1px 6px; color: #18211C; }
        </style>
        </head>
        <body>
        <main lang="ru"__HIDE_RU__>
          <h1>Служба aiflow не запущена</h1>
          <p>Очередь задач и панель ведёт служба. Запустите её командой <code>aiflow up</code> в любом терминале —
          эта страница откроет панель сама, как только служба ответит.</p>
          <p>Чтобы служба запускалась при входе в систему: <code>aiflow app</code>.</p>
        </main>
        <main lang="en"__HIDE_EN__>
          <h1>The aiflow service is not running</h1>
          <p>The service runs the task queue and the panel. Start it with <code>aiflow up</code> in any terminal —
          this page opens the panel by itself as soon as the service answers.</p>
          <p>To start the service when you sign in: <code>aiflow app</code>.</p>
        </main>
        <script>
          let lang = null;
          try { lang = localStorage.getItem("aiflow.lang"); } catch (e) {}
          if (lang === "en" || lang === "ru") {
            document.documentElement.lang = lang;
            for (const m of document.querySelectorAll("main")) m.hidden = m.lang !== lang;
          }
          setInterval(async () => {
            try { const r = await fetch("/api/tray", { cache: "no-store" }); if (r.ok) location.replace("/"); } catch (e) {}
          }, 3000);
        </script>
        </body>
        </html>

        """;

    /// <summary><c>offline_page</c>: the page in <paramref name="lang"/>, the other language hidden. LF line ends.</summary>
    public static string OfflinePage(string lang)
    {
        var en = lang == "en";
        return OfflineTemplate.Replace("\r\n", "\n", StringComparison.Ordinal)
            .Replace("__LANG__", lang, StringComparison.Ordinal)
            .Replace("__HIDE_RU__", en ? " hidden" : string.Empty, StringComparison.Ordinal)
            .Replace("__HIDE_EN__", en ? string.Empty : " hidden", StringComparison.Ordinal);
    }
}
