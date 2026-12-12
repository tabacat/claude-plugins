"""Панель aiflow как устанавливаемое веб-приложение (PWA): манифест, значки, service worker.

Браузер разрешает установку со страницы на 127.0.0.1 без HTTPS. Установленное приложение получает своё окно,
свой значок на панели задач и счётчик на нём; службу оно не запускает — это делает автозапуск.
"""
from __future__ import annotations

import functools
import json
import math
import struct
import sys
import zlib
from pathlib import Path

from aiflow_core import lang

# description и lang — по языку интерфейса, в manifest_json()
MANIFEST = {
    "name": "aiflow",
    "short_name": "aiflow",
    "id": "/",
    "start_url": "/",
    "scope": "/",
    "display": "standalone",
    # приложение уже открыто — повторный запуск (клик по уведомлению, значок у часов) показывает то же окно
    "launch_handler": {"client_mode": ["focus-existing", "auto"]},
    "background_color": "#EDF0EC",
    "theme_color": "#EDF0EC",
    "icons": [
        {"src": "/icon-192.png", "sizes": "192x192", "type": "image/png", "purpose": "any"},
        {"src": "/icon-512.png", "sizes": "512x512", "type": "image/png", "purpose": "any"},
    ],
}

# Переходы по страницам — сначала сеть; служба не отвечает — страница «служба не запущена» из кэша.
SERVICE_WORKER = """const CACHE = "aiflow-v1";
self.addEventListener("install", (e) => {
  e.waitUntil(caches.open(CACHE).then((c) => c.add("/offline.html")));
  self.skipWaiting();
});
self.addEventListener("activate", (e) => e.waitUntil(self.clients.claim()));
self.addEventListener("fetch", (e) => {
  if (e.request.mode !== "navigate") return;
  e.respondWith(fetch(e.request).catch(() => caches.match("/offline.html")));
});
"""

# Страница кэшируется service worker'ом один раз, поэтому в ней оба языка: показывается язык, который панель
# запомнила в localStorage (aiflow.lang), а без него — язык службы на момент, когда страницу отдали.
OFFLINE_PAGE = """<!doctype html>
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
"""


DESCRIPTION = {"ru": "Очередь задач Claude Code: что ждёт вас и что идёт само",
               "en": "Claude Code task queue: what waits for you and what runs by itself"}
_ui_lang = lang  # параметр manifest_json(lang=…) закрывает имя функции

# Файлы для aiflow-server: он раздаёт панель сам и берёт их из релиза плагина. Источник — генератор ниже,
# файлы в web/ — его вывод (тест сверяет их побайтно). Перегенерировать:
#   python -X utf8 plugins/aiflow/scripts/aiflow_pwa.py --write-web
WEB_DIR = Path(__file__).resolve().parent.parent / "web"


def manifest_json(lang: str | None = None) -> bytes:
    """Манифест на языке lang ("ru"/"en"); без него — на языке интерфейса службы."""
    lg = lang if lang in DESCRIPTION else _ui_lang()
    if lg not in DESCRIPTION:
        lg = "en"
    m = dict(MANIFEST, lang=lg, description=DESCRIPTION[lg])
    return json.dumps(m, ensure_ascii=False).encode("utf-8")


def web_assets() -> dict[str, bytes]:
    """Значки и манифесты на обоих языках — то, что служба отдаёт сама, для раздачи с aiflow-server."""
    return {"icon-192.png": icon_png(192), "icon-512.png": icon_png(512),
            "manifest.ru.webmanifest": manifest_json("ru"), "manifest.en.webmanifest": manifest_json("en")}


def write_web_assets(directory: Path | str = WEB_DIR) -> list[Path]:
    out = Path(directory)
    out.mkdir(parents=True, exist_ok=True)
    written = []
    for name, data in web_assets().items():
        (out / name).write_bytes(data)
        written.append(out / name)
    return written


def offline_page() -> str:
    """Страница «служба не запущена» на языке интерфейса (второй язык спрятан)."""
    en = lang() == "en"
    return (OFFLINE_PAGE.replace("__LANG__", lang()).replace("__HIDE_RU__", " hidden" if en else "")
            .replace("__HIDE_EN__", "" if en else " hidden"))


def _png(size: int, rgba: bytes) -> bytes:
    def chunk(kind: bytes, data: bytes) -> bytes:
        return struct.pack(">I", len(data)) + kind + data + struct.pack(">I", zlib.crc32(kind + data) & 0xFFFFFFFF)
    rows = b"".join(b"\x00" + rgba[y * size * 4:(y + 1) * size * 4] for y in range(size))
    return (b"\x89PNG\r\n\x1a\n" + chunk(b"IHDR", struct.pack(">IIBBBBB", size, size, 8, 6, 0, 0, 0))
            + chunk(b"IDAT", zlib.compress(rows, 9)) + chunk(b"IEND", b""))


@functools.lru_cache(maxsize=4)
def icon_png(size: int) -> bytes:
    """Значок приложения: синий круг с белой буквой «a» — тот же, что рядом с часами. Рисуется без сторонних
    пакетов: расстояние до края каждой фигуры даёт сглаживание."""
    blue = (42, 120, 214)
    out = bytearray(size * size * 4)
    ring_c, ring_r, half_w = (0.455 * size, 0.56 * size), 0.155 * size, 0.0425 * size
    bar_c, bar_h, bar_rr = (0.655 * size, 0.545 * size), (0.0425 * size, 0.2125 * size), 0.04 * size
    centre, radius = size / 2, 0.47 * size

    def cover(d: float) -> float:  # d — расстояние до края фигуры, отрицательное внутри
        return 0.0 if d >= 0.5 else 1.0 if d <= -0.5 else 0.5 - d

    i = 0
    for y in range(size):
        py = y + 0.5
        for x in range(size):
            px = x + 0.5
            a = cover(math.hypot(px - centre, py - centre) - radius)
            if a > 0.0:
                ring = abs(math.hypot(px - ring_c[0], py - ring_c[1]) - ring_r) - half_w
                qx = abs(px - bar_c[0]) - bar_h[0] + bar_rr
                qy = abs(py - bar_c[1]) - bar_h[1] + bar_rr
                bar = math.hypot(max(qx, 0.0), max(qy, 0.0)) + min(max(qx, qy), 0.0) - bar_rr
                w = cover(min(ring, bar))
                out[i] = int(blue[0] + (255 - blue[0]) * w)
                out[i + 1] = int(blue[1] + (255 - blue[1]) * w)
                out[i + 2] = int(blue[2] + (255 - blue[2]) * w)
                out[i + 3] = int(255 * a)
            i += 4
    return _png(size, bytes(out))


if __name__ == "__main__":
    if sys.argv[1:] != ["--write-web"]:
        sys.exit("usage: python -X utf8 plugins/aiflow/scripts/aiflow_pwa.py --write-web")
    for path in write_web_assets():
        print(path)
