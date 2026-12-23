namespace Aiflow.Server.Panel;

/// <summary>
/// The files of the installed panel app that only the local panel serves: the service worker and the page "the service is
/// not running" that it shows when the service does not answer; and the sign-in page of the local panel, which looks the
/// same. The hub has none of them: its page is not an installed app of a machine, and its sign-in is OIDC.
/// </summary>
public static class PwaFiles
{
    /// <summary>Navigations go to the network first; when the service does not answer, the cached offline page.</summary>
    public const string ServiceWorker = """
        const CACHE = "aiflow-v2";
        self.addEventListener("install", (e) => {
          e.waitUntil(caches.open(CACHE).then((c) => c.add("/offline.html")));
          self.skipWaiting();
        });
        self.addEventListener("activate", (e) => e.waitUntil(caches.keys()
          .then((names) => Promise.all(names.filter((n) => n.startsWith("aiflow-") && n !== CACHE).map((n) => caches.delete(n))))
          .then(() => self.clients.claim())));
        self.addEventListener("fetch", (e) => {
          if (e.request.mode !== "navigate") return;
          e.respondWith(fetch(e.request).catch(() => caches.match("/offline.html")));
        });

        """;

    // the head of the two small pages: what they share
    private const string Head = """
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
          form { display: flex; gap: 8px; }
          input, button { font: inherit; border: 1px solid #CDD5CE; border-radius: 4px; padding: 6px 10px; color: #18211C; background: #F7F8F5; }
          input { flex: 1; min-width: 0; }
          button { cursor: pointer; }
          .stale { color: #18211C; font-weight: 600; }
        </style>
        </head>
        <body>

        """;

    // the language the panel remembered in localStorage (aiflow.lang) in place of the one the page was served in
    private const string LangScript = """
          let lang = null;
          try { lang = localStorage.getItem("aiflow.lang"); } catch (e) {}
          if (lang === "en" || lang === "ru") {
            document.documentElement.lang = lang;
            for (const m of document.querySelectorAll("main")) m.hidden = m.lang !== lang;
          }

        """;

    // The sign-in page of the local panel (LocalAuth): it holds no token and no data. The script takes a link or a code
    // and keeps the #… of the address: a notification button leads to its task after the sign-in too. A browser that is
    // signed in gets here when it followed a link of another site (the cookie is SameSite=Strict): then it goes on.
    private const string SignInTemplate = Head + """
        <main lang="ru"__HIDE_RU__>
          <h1>Вход в панель aiflow</h1>
          <p>Выполните <code>aiflow ui</code> в терминале и откройте ссылку, которую он напечатает, или вставьте её сюда.</p>
          __STALE_RU__<form action="/signin" method="get">
            <input name="code" type="text" required autocomplete="off" spellcheck="false" aria-label="Ссылка или код входа" placeholder="Ссылка или код">
            <button type="submit">Войти</button>
          </form>
        </main>
        <main lang="en"__HIDE_EN__>
          <h1>Sign in to the aiflow panel</h1>
          <p>Run <code>aiflow ui</code> in a terminal and open the link it prints, or paste it here.</p>
          __STALE_EN__<form action="/signin" method="get">
            <input name="code" type="text" required autocomplete="off" spellcheck="false" aria-label="Sign-in link or code" placeholder="Link or code">
            <button type="submit">Sign in</button>
          </form>
        </main>
        <script nonce="__NONCE__">

        """ + LangScript + """
          document.querySelector("main:not([hidden]) input").focus();
          for (const form of document.forms) form.addEventListener("submit", (e) => {
            e.preventDefault();
            const text = form.elements.code.value.trim();
            const link = /[?&]code=([^&#\s]+)/.exec(text);
            const hash = location.hash || (/#\S+/.exec(text) || [""])[0];
            location.assign("/signin?code=" + encodeURIComponent(link ? link[1] : text.split("#")[0]) + hash);
          });
          (async () => {
            try {
              if (Date.now() - Number(sessionStorage.getItem("aiflow.signin")) < 10000) return;  // once, not in a loop
              if (!(await fetch("/api/tray", { cache: "no-store" })).ok) return;
              sessionStorage.setItem("aiflow.signin", String(Date.now()));
              const own = location.pathname === "/preview" || location.pathname.startsWith("/terminal/");  // a page of its own window
              location.replace(own ? location.pathname + location.search : "/signin" + location.hash);
            } catch (e) {}
          })();
        </script>
        </body>
        </html>

        """;

    /// <summary>
    /// The sign-in page in <paramref name="lang"/>, the other language hidden; <paramref name="stale"/> adds the line
    /// "this link was used already or is out of date". <paramref name="nonce"/> allows its script. LF line ends.
    /// </summary>
    public static string SignInPage(string lang, string nonce, bool stale) => Localized(SignInTemplate, lang)
        .Replace("__NONCE__", nonce, StringComparison.Ordinal)
        .Replace("__STALE_RU__", stale ? "<p class=\"stale\" role=\"alert\">Ссылка уже использована или устарела.</p>\n  " : string.Empty, StringComparison.Ordinal)
        .Replace("__STALE_EN__", stale ? "<p class=\"stale\" role=\"alert\">This link was used already or is out of date.</p>\n  " : string.Empty, StringComparison.Ordinal);

    // The service worker caches the page once, so it has both languages: the one the panel remembered in localStorage
    // (aiflow.lang) is shown, without it the language of the service when the page was served. Any answer means that the
    // service runs: "/" then shows the panel or the sign-in page.
    private const string OfflineTemplate = Head + """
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

        """ + LangScript + """
          setInterval(async () => {
            try { await fetch("/api/tray", { cache: "no-store" }); location.replace("/"); } catch (e) {}
          }, 3000);
        </script>
        </body>
        </html>

        """;

    /// <summary>The page "the service is not running" in <paramref name="lang"/>, the other language hidden. LF line ends.</summary>
    public static string OfflinePage(string lang) => Localized(OfflineTemplate, lang);

    private static string Localized(string template, string lang)
    {
        var en = lang == "en";
        return template.Replace("\r\n", "\n", StringComparison.Ordinal)
            .Replace("__LANG__", lang, StringComparison.Ordinal)
            .Replace("__HIDE_RU__", en ? " hidden" : string.Empty, StringComparison.Ordinal)
            .Replace("__HIDE_EN__", en ? string.Empty : " hidden", StringComparison.Ordinal);
    }
}
