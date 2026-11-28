#!/usr/bin/env python3
"""A stand-in for the mod sites during the UI smoke test, so it runs offline and the same way
every time: a Thunderstore community with two mods, their details, icons and a download.
Nexus GraphQL answers 503 (shows the error path). Usage: fake_sites.py <port>"""
import io
import json
import struct
import sys
import zipfile
import zlib
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer

PORT = int(sys.argv[1])
BASE = f"http://127.0.0.1:{PORT}"


def png(r, g, b, size=64):
    row = b"\x00" + bytes([r, g, b]) * size
    raw = zlib.compress(row * size)

    def chunk(kind, data):
        return struct.pack(">I", len(data)) + kind + data + struct.pack(">I", zlib.crc32(kind + data) & 0xFFFFFFFF)

    return b"\x89PNG\r\n\x1a\n" + chunk(b"IHDR", struct.pack(">IIBBBBB", size, size, 8, 2, 0, 0, 0)) + chunk(b"IDAT", raw) + chunk(b"IEND", b"")


def mod_zip():
    buf = io.BytesIO()
    with zipfile.ZipFile(buf, "w") as z:
        z.writestr("manifest.json", json.dumps({"name": "MoreCompany", "version_number": "1.14.0"}))
        z.writestr("BepInEx/plugins/MoreCompany.dll", b"\0" * 2048)
    return buf.getvalue()


MODS = [
    ("notnotnotswipez", "MoreCompany", "A stable lobby player count expansion mod.", 1117467, "1.14.0", (90, 140, 230)),
    ("BepInEx", "BepInExPack", "BepInEx pack for Mono Unity games.", 34514741, "5.4.2100", (230, 120, 80)),
]


def listing():
    return {"count": len(MODS), "next": None, "previous": None, "results": [
        {"categories": [{"id": "1", "name": "Mods", "slug": "mods"}], "community_identifier": "lethal-company",
         "description": d, "download_count": n, "icon_url": f"{BASE}/icons/{name}.png", "is_nsfw": False,
         "last_updated": "2026-04-25T01:28:42Z", "datetime_created": "2023-11-16T04:46:27Z", "name": name,
         "namespace": ns, "rating_count": 500} for ns, name, d, n, _, _ in MODS]}


def package(ns, name):
    for m in MODS:
        if m[0] == ns and m[1] == name:
            deps = ["BepInEx-BepInExPack-5.4.2100"] if name == "MoreCompany" else []
            return {"namespace": ns, "name": name, "full_name": f"{ns}-{name}", "owner": ns,
                    "date_updated": "2026-04-25T01:28:42Z", "latest": {
                        "version_number": m[4], "description": m[2], "icon": f"{BASE}/icons/{name}.png",
                        "dependencies": deps, "download_url": f"{BASE}/download/{ns}-{name}.zip", "downloads": m[3]},
                    "community_listings": [{"categories": ["Mods"], "community": "lethal-company"}]}
    return None


# GTA sites have no API: Luma reads their pages. Small pages in each site's markup.
GTAINSIDE_LIST = """<nav><a href="/sanandreas/cars">Cars (5000)</a><a href="/sanandreas/mods">Mods (900)</a><a href="/sanandreas/skins">Skins (800)</a></nav>
<a class="custombox mod" href="/sanandreas/mods/enb-series/119369-sa-directx-2-0"><div style="background-image: url('/icons/SA_DirectX.png')"></div>
<h3 class="headline_mod">SA_DirectX 2.0</h3><div><i class="fas fa-user"></i> Makarus</div>
<div><i class="fas fa-thumbs-up"></i> 647 | <i class="fas fa-calendar-alt"></i> 05/30/2018 | <i class="fas fa-download"></i> 7,127,233</div></a>
<a class="custombox mod" href="/sanandreas/mods/scripts/12345-smoke-trainer"><div style="background-image: url('/icons/Trainer.png')"></div>
<h3 class="headline_mod">Smoke Trainer</h3><div><i class="fas fa-user"></i> Luma</div>
<div><i class="fas fa-thumbs-up"></i> 12 | <i class="fas fa-calendar-alt"></i> 11/20/2026 | <i class="fas fa-download"></i> 1,024</div></a>"""

GTAINSIDE_MOD = """<h1 class="margin0">SA_DirectX 2.0</h1><li><i class="fas fa-calendar-alt"></i>05/30/2018</li>
<li class="margintop5"><i class="fas fa-user"></i>Makarus</li><i class="fa fa-download"></i> 7,127,233 Downloads
<a data-lightbox="image-1" href="/icons/SA_DirectX.png">x</a>
<div id="moreContentDiv" class="overflowhidden"> New lighting and shaders for San Andreas. </div> <span class="width100"></span>"""

LIBERTYCITY_LIST = """<div class="fileblock  menup"> <h3><a class="a_title pjx"  href="/files/gta-san-andreas/93-smoke-pack.html">Smoke Pack</a></h3>
<img src="/icons/Smoke.png"><div class="p_value m_value"><a href="/files/gta-san-andreas/">GTA San Andreas</a> / <a href="/files/gta-san-andreas/mods/">Mods</a></div>
<div class="p_row"><span class="p_title">Author:</span> <div class="p_value" title="Luma"><a href="#">Luma</a></div></div>
<div class="p_row"><span class="p_title">Uploaded:</span> <div class="p_value">20 July 2026</div></div>
<div class="p_row"><span class="p_title">Downloads:</span> <div class="p_value">89.8K</div></div><div class="description">A pack for the smoke test.</div></div>"""

GTA5MODS_LIST = """<div class="file-list-obj"><a href="/scripts/smoke-menu" title="Smoke Menu"><img src="/icons/Menu.png" /></a>
<div class="name"><a href="/scripts/smoke-menu" title="Smoke Menu">Smoke Menu</a></div><div class="version">1.0</div>
<a href="/users/luma" title="luma">luma</a><span title="1,024 Downloads">1K</span><span title="12 Likes">12</span></div>"""


def gta_page(path):
    """The page a GTA site stand-in serves for this path, or None."""
    if "/icons/" in path:
        return None
    if path.startswith("/gtainside/"):
        return GTAINSIDE_MOD if "/mods/enb-series/" in path else GTAINSIDE_LIST
    if path.startswith("/libertycity/"):
        return LIBERTYCITY_LIST
    if path.startswith("/gta5mods/"):
        return GTA5MODS_LIST
    return None


class Handler(BaseHTTPRequestHandler):
    def log_message(self, *args):
        pass

    def send(self, code, body, kind="application/json"):
        if isinstance(body, (dict, list)):
            body = json.dumps(body).encode()
        self.send_response(code)
        self.send_header("Content-Type", kind)
        self.send_header("Content-Length", str(len(body)))
        self.end_headers()
        self.wfile.write(body)

    def do_GET(self):
        path = self.path.split("?")[0]
        parts = [p for p in path.split("/") if p]
        if path.startswith("/api/cyberstorm/listing/"):
            return self.send(200, listing())
        if path.startswith("/api/cyberstorm/community/"):
            return self.send(200, {"package_categories": [{"id": "1", "name": "Mods", "slug": "mods"}, {"id": "2", "name": "Cosmetics", "slug": "cosmetics"}]})
        if path.startswith("/api/experimental/package/") and path.endswith("/readme/"):
            return self.send(200, {"markdown": f"# {parts[4]}\n\nA mod used by Luma's UI smoke test.\n\n* Works offline\n* Has a dependency"})
        if path.startswith("/api/experimental/package/") and len(parts) == 5:
            p = package(parts[3], parts[4])
            return self.send(200, p) if p else self.send(404, {"detail": "Not found."})
        if (page := gta_page(path)) is not None:
            return self.send(200, f"<html><body>{page}</body></html>".encode(), "text/html; charset=utf-8")
        if "/icons/" in path:
            name = parts[-1][:-4]
            color = next((m[5] for m in MODS if m[1] == name), (128, 128, 128))
            return self.send(200, png(*color), "image/png")
        if path.startswith("/download/"):
            return self.send(200, mod_zip(), "application/zip")
        self.send(404, {"detail": "Not found."})

    def do_POST(self):
        self.send(503, {"errors": [{"message": "Smoke test: no Nexus here."}]})


ThreadingHTTPServer(("127.0.0.1", PORT), Handler).serve_forever()
