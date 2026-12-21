"""Package-private YouTube Music catalogue and stream resolver. No desktop companion.

Stdio carries bounded JSON; the loopback server serves only previously resolved
audio under unguessable URLs. It never accepts an arbitrary destination URL.
"""
import concurrent.futures
import ctypes
from ctypes import wintypes
import http.server
import hashlib
import json
import os
from pathlib import Path
import re
import secrets
import socket
import subprocess
import sys
import threading
import time
from urllib.parse import urlparse, parse_qs

MAX_ITEMS = 500
MAX_LINE = 2 * 1024 * 1024
VIDEO_ID = re.compile(r"^[A-Za-z0-9_-]{11}$")


class StreamUnavailableError(Exception):
    """Closed protocol category; provider exception text/URLs never cross IPC."""


def browser_executable(environment=None):
    environment = os.environ if environment is None else environment
    # Match Now Playing's preference: installed Chrome first, then Edge.
    candidates = [Path(environment.get(name, "")) / suffix
                  for suffix in ("Google/Chrome/Application/chrome.exe", "Microsoft/Edge/Application/msedge.exe")
                  for name in ("PROGRAMFILES", "PROGRAMFILES(X86)", "LOCALAPPDATA")]
    return next((path for path in candidates if path.is_file()), None)


def browser_arguments(profile, port):
    if not 1 <= port <= 65535:
        raise ValueError("invalid_browser_port")
    return [f"--remote-debugging-port={port}", "--remote-debugging-address=127.0.0.1",
            "--user-data-dir=" + str(profile), "--no-first-run", "--no-default-browser-check",
            "--disable-background-mode", "--new-window",
            "https://accounts.google.com/ServiceLogin?service=youtube&continue=https%3A%2F%2Fmusic.youtube.com%2F"]


def make_client(auth, timeout=None):
    import requests
    from ytmusicapi import YTMusic
    class BoundedSession(requests.Session):
        def request(self, method, url, **kwargs):
            if timeout is not None:
                # ytmusicapi injects timeout=30 even for a supplied session.
                kwargs["timeout"] = timeout
            else:
                kwargs.setdefault("timeout", (8, 15))
            return super().request(method, url, **kwargs)
    return YTMusic(auth=json.dumps(auth) if auth else None, requests_session=BoundedSession())


def protected(data, decrypt=False):
    """Windows DPAPI, current user; auth is never stored as plaintext JSON."""
    class Blob(ctypes.Structure):
        _fields_ = [("size", wintypes.DWORD), ("data", ctypes.POINTER(ctypes.c_ubyte))]
    buffer = ctypes.create_string_buffer(data)
    source = Blob(len(data), ctypes.cast(buffer, ctypes.POINTER(ctypes.c_ubyte)))
    target = Blob()
    crypt = ctypes.WinDLL("crypt32", use_last_error=True)
    kernel = ctypes.WinDLL("kernel32", use_last_error=True)
    function = crypt.CryptUnprotectData if decrypt else crypt.CryptProtectData
    function.argtypes = [ctypes.POINTER(Blob), ctypes.c_void_p, ctypes.c_void_p,
                         ctypes.c_void_p, ctypes.c_void_p, wintypes.DWORD, ctypes.POINTER(Blob)]
    function.restype = wintypes.BOOL
    kernel.LocalFree.argtypes = [ctypes.c_void_p]
    kernel.LocalFree.restype = ctypes.c_void_p
    if not function(ctypes.byref(source), None, None, None, None, 1, ctypes.byref(target)):
        raise OSError("Session protection failed")
    try:
        return ctypes.string_at(target.data, target.size)
    finally:
        kernel.LocalFree(target.data)


def valid_stream_url(url):
    if not isinstance(url, str) or len(url) > 16384 or any(c in url for c in "\r\n\0"):
        return False
    try:
        parsed = urlparse(url)
        return (parsed.scheme == "https" and (parsed.hostname or "").endswith(".googlevideo.com")
                and parsed.username is None and parsed.password is None and parsed.port in (None, 443))
    except ValueError:
        return False


def stream_expiry(url, now):
    try:
        values = parse_qs(urlparse(url).query, max_num_fields=256).get("expire", [])
        if len(values) == 1 and values[0].isdigit():
            return min(int(values[0]), now + 6 * 60 * 60)
    except (ValueError, OverflowError):
        pass
    return None


class StreamUrlCache:
    """Bounded current-user encrypted URLs; never stores audio or loopback tokens."""
    MAX_ENTRIES = 512
    MAX_BYTES = 4 * 1024 * 1024
    SAFETY_MARGIN = 120
    HEADER_NAMES = {"user-agent", "referer", "origin"}

    def __init__(self, root, auth):
        self.root = Path(root)
        self.path = self.root / "stream-urls.dpapi"
        self.account = self.fingerprint(auth)
        self.entries = {}
        if self.safe_path():
            try:
                with self.path.open("rb") as file:
                    encrypted = file.read(self.MAX_BYTES + 1)
                if len(encrypted) > self.MAX_BYTES:
                    return
                document = json.loads(protected(encrypted, decrypt=True))
                if document.get("version") != 1 or document.get("account") != self.account:
                    return
                entries = document.get("entries")
                if not isinstance(entries, dict) or len(entries) > self.MAX_ENTRIES:
                    return
                now = time.time()
                self.entries = {video: value for video, value in entries.items() if self.valid(video, value, now)}
            except (OSError, ValueError, TypeError, AttributeError, RecursionError):
                pass

    @staticmethod
    def fingerprint(auth):
        return hashlib.sha256(json.dumps(auth, sort_keys=True, separators=(",", ":")).encode("utf-8")).hexdigest()

    def safe_path(self):
        return not any(path.is_symlink() or path.is_junction() for path in (self.root, self.path))

    @classmethod
    def valid(cls, video, entry, now):
        if not isinstance(video, str) or not VIDEO_ID.fullmatch(video) or not isinstance(entry, dict):
            return False
        url, headers, expiry = entry.get("url"), entry.get("headers"), entry.get("expires")
        if not valid_stream_url(url) or not isinstance(headers, dict) or len(headers) > 3:
            return False
        if not all(isinstance(key, str) and key.lower() in cls.HEADER_NAMES and isinstance(value, str)
                   and len(value) <= 2048 and not any(c in value for c in "\r\n\0") for key, value in headers.items()):
            return False
        signed_expiry = stream_expiry(url, now)
        return (isinstance(expiry, (float, int)) and signed_expiry is not None
                and now + cls.SAFETY_MARGIN < expiry <= signed_expiry)

    def get(self, video):
        entry = self.entries.pop(video, None)
        if entry is None or not self.valid(video, entry, time.time()):
            return None
        self.entries[video] = entry
        return dict(entry, headers=dict(entry["headers"]))

    def put(self, video, stream):
        now = time.time()
        entry = {name: stream[name] for name in ("url", "headers", "expires")}
        if not self.valid(video, entry, now):
            return
        self.entries = {key: value for key, value in self.entries.items() if self.valid(key, value, now)}
        self.entries.pop(video, None)
        self.entries[video] = entry
        sizes = {key: len(json.dumps(value, separators=(",", ":")).encode("utf-8")) + len(key) + 8
                 for key, value in self.entries.items()}
        total = sum(sizes.values())
        while len(self.entries) > self.MAX_ENTRIES or total > self.MAX_BYTES - 65536:
            oldest = next(iter(self.entries))
            self.entries.pop(oldest)
            total -= sizes[oldest]
        self.save()

    def remove(self, video):
        if self.entries.pop(video, None) is not None:
            self.save()

    def reset(self, auth):
        self.account = self.fingerprint(auth)
        self.entries.clear()
        if self.safe_path():
            try: self.path.unlink(missing_ok=True)
            except OSError: pass

    def save(self):
        if not self.safe_path():
            return
        write_protected_json(self.path, {"version": 1, "account": self.account, "entries": self.entries}, self.MAX_BYTES)


def write_protected_json(path, document, limit):
    import tempfile
    temporary = None
    try:
        data = json.dumps(document, separators=(",", ":"), allow_nan=False).encode("utf-8")
        if len(data) > limit:
            return
        encrypted = protected(data)
        if len(encrypted) > limit:
            return
        with tempfile.NamedTemporaryFile(dir=path.parent, prefix=".music-cache-", suffix=".tmp", delete=False) as file:
            temporary = Path(file.name)
            file.write(encrypted)
        os.replace(temporary, path)
    except (OSError, ValueError):
        pass  # Optional cache IO cannot prevent playback.
    finally:
        if temporary is not None:
            try: temporary.unlink(missing_ok=True)
            except OSError: pass


def artwork(item):
    # Watch/radio tracks use singular "thumbnail"; catalogue results use "thumbnails".
    thumbnail_values = item.get("thumbnails") or item.get("thumbnail") or []
    thumbnails = [t for t in thumbnail_values if isinstance(t, dict) and str(t.get("url", "")).startswith("https://")]
    image = min(thumbnails, key=lambda t: abs(int(t.get("width") or 300) - 300), default={})
    return str(image.get("url", ""))[:2048]


def normalize(item, kind=None, *, fallback_artwork=""):
    if not isinstance(item, dict):
        return None
    video = str(item.get("videoId") or "")
    browse_id = str(item.get("browseId") or "")
    playlist_id = str(item.get("playlistId") or "")
    inferred = str(item.get("resultType") or item.get("type") or "").lower()
    if not inferred:
        inferred = "album" if browse_id.startswith("MPRE") else "artist" if browse_id.startswith("UC") else "playlist"
    kind = "song" if VIDEO_ID.fullmatch(video) else kind or inferred
    if kind not in {"song", "album", "artist", "playlist"}:
        return None
    # ytmusicapi maps greyed-out playlist/album rows to this boolean.
    # Keep unknown availability, but never queue a song explicitly unavailable.
    if kind == "song" and item.get("isAvailable") is False:
        return None
    # Library albums include a playback playlistId as well as their browseId.
    # get_album requires the latter; a playlist ID cannot open an album page.
    key = video if kind == "song" else browse_id if kind in {"album", "artist"} else playlist_id or browse_id
    if not key or len(key) > 256:
        return None
    title = str(item.get("title") or item.get("artist") or "Untitled")[:160]
    artists = item.get("artists") or []
    subtitle = ", ".join(str(a.get("name", "")) for a in artists if isinstance(a, dict))[:180]
    rating = item.get("likeStatus")
    return dict(id=key, kind=kind, title=title, subtitle=subtitle, artwork=artwork(item) or fallback_artwork,
                liked=rating == "LIKE" if rating in {"LIKE", "DISLIKE", "INDIFFERENT"} else None)


def items(values, kind=None, *, fallback_artwork=""):
    return [entry for value in (values or [])[:MAX_ITEMS] if (entry := normalize(value, kind, fallback_artwork=fallback_artwork))]


def make_downloader(auth):
    from yt_dlp import YoutubeDL
    import http.cookiejar

    class Quiet:
        def debug(self, *_): pass
        def warning(self, *_): pass
        def error(self, *_): pass

    downloader = YoutubeDL({"quiet": True, "no_warnings": True, "logger": Quiet(),
                           "format": "bestaudio[ext=m4a]/bestaudio/best", "noplaylist": True,
                           "socket_timeout": 12, "retries": 1, "extractor_retries": 1,
                           "cachedir": False, "skip_download": True,
                           "js_runtimes": {"quickjs": {"path": str(Path(sys.executable).parent / "qjs.exe")}}})
    for part in auth.get("cookie", "").split(";"):
        name, separator, value = part.strip().partition("=")
        if separator:
            downloader.cookiejar.set_cookie(http.cookiejar.Cookie(0, name, value, None, False,
                ".youtube.com", True, True, "/", True, True, None, True, None, None, {}))
    return downloader


class ResolverLane:
    """One reusable mutable extractor, never entered concurrently.

    Contending foreground requests use request-local instances, bounded by the
    existing service worker pool, rather than queueing behind an older selection.
    """
    MAX_EXTRACTIONS = 32

    def __init__(self):
        self.lock = threading.Lock()
        self.downloader = None
        self.generation = None
        self.uses = 0

    @staticmethod
    def dispose(downloader):
        if downloader is not None:
            try: downloader.close()
            except Exception: pass

    def clear(self):
        downloader, self.downloader = self.downloader, None
        self.generation, self.uses = None, 0
        self.dispose(downloader)

    def retire(self, generation=None):
        # An in-flight extractor owns its resources until its finally block.
        if self.lock.acquire(blocking=False):
            try:
                if generation is None or generation != self.generation:
                    self.clear()
            finally:
                self.lock.release()

    def extract(self, video, auth, generation, is_current):
        if not is_current(generation):
            raise RuntimeError("session_changed")
        url = "https://music.youtube.com/watch?v=" + video
        if not self.lock.acquire(blocking=False):
            temporary = make_downloader(auth)
            try:
                if not is_current(generation):
                    raise RuntimeError("session_changed")
                return temporary.extract_info(url, download=False)
            finally:
                self.dispose(temporary)
        try:
            if not is_current(generation):
                raise RuntimeError("session_changed")
            if self.generation != generation or self.uses >= self.MAX_EXTRACTIONS:
                self.clear()
            if self.downloader is None:
                self.downloader = make_downloader(auth)
                self.generation = generation
            if not is_current(generation):
                raise RuntimeError("session_changed")
            self.uses += 1
            return self.downloader.extract_info(url, download=False)
        except Exception:
            # Do not retain partially failed extractor state for the next song.
            self.clear()
            raise
        finally:
            if not is_current(generation):
                self.clear()
            self.lock.release()


class MusicService:
    def __init__(self, root):
        self.root = Path(root)
        self.root.mkdir(parents=True, exist_ok=True)
        self.auth_path = self.root / "session.dpapi"
        self.playback_path = self.root / "playback.dpapi"
        self.playback_revision = 0
        self.auth = {}
        if self.auth_path.exists():
            try:
                self.auth = json.loads(protected(self.auth_path.read_bytes(), decrypt=True))
            except Exception:
                pass  # An expired/different-user session returns to sign-in.
        self.lock = threading.RLock()
        self.auth_gate = threading.Lock()
        self.rating_gate = threading.Lock()
        self.suggestion_gate = threading.Lock()
        self.suggestion_cache = {}
        self.suggestion_next_request = 0.0
        self.auth_cancel = threading.Event()
        self.generation = 0
        self.export_page = None
        self.cache = {}
        self.url_cache = StreamUrlCache(self.root, self.auth)
        self.streams = {}
        self.stream_keys = {}
        self.resolving = {}
        self.prefetch_work = None
        self.next_prefetch = None
        self.audio_prefix = None  # One exact stream in the current account generation.
        self.foreground_resolver = ResolverLane()
        self.prefetch_resolver = ResolverLane()
        self.stopping = threading.Event()
        self.prefetch = concurrent.futures.ThreadPoolExecutor(max_workers=1)
        self.secret = secrets.token_urlsafe(32)
        self.player_origin = None
        self.server = self.create_server()
        threading.Thread(target=self.server.serve_forever, daemon=True).start()

    def is_current_session(self, generation):
        with self.lock:
            return generation == self.generation and not self.stopping.is_set()

    def retire_resolvers(self, generation=None):
        self.foreground_resolver.retire(generation)
        self.prefetch_resolver.retire(generation)

    def client(self):
        with self.lock:
            auth = dict(self.auth)
        return make_client(auth)

    def status(self, args):
        with self.lock:
            result = {"connected": bool(self.auth), "accountGeneration": self.generation}
            if args.get("restorePlayback"):
                result["playback"] = self.read_playback()
            return result

    def safe_playback_path(self):
        return not any(p.is_symlink() or p.is_junction() for p in (self.root, self.playback_path))

    def read_playback(self):
        try:
            if not self.safe_playback_path():
                return None
            with self.playback_path.open("rb") as file:
                blob = file.read(MAX_LINE + 1)
            if len(blob) > MAX_LINE:
                return None
            record = json.loads(protected(blob, decrypt=True))
            if record.get("version") != 1 or record.get("account") != self.url_cache.account:
                return None
            value = record.get("playback")
            # A bad checkpoint must never make the startup status reply invalid.
            if not isinstance(value, dict) or set(value) - {"songs", "index", "position", "duration", "repeat", "originalOrder"}:
                return None
            songs = value.get("songs")
            order = value.get("originalOrder")
            if (not isinstance(songs, list) or not 0 < len(songs) <= MAX_ITEMS
                    or any(not isinstance(song, dict) or set(song) - {"id", "title", "subtitle", "artwork"}
                           or any(not isinstance(field, str) for field in song.values()) for song in songs)
                    or (order is not None and (not isinstance(order, list) or len(order) > MAX_ITEMS
                                               or not all(type(i) is int for i in order)))
                    or any(isinstance(value.get(key), (dict, list)) for key in ("index", "position", "duration", "repeat"))):
                return None
            if len(json.dumps(value, allow_nan=False, separators=(",", ":"))) < MAX_LINE - 4096:
                return value
        except (OSError, ValueError, TypeError, AttributeError, RecursionError):
            pass
        return None

    def clear_playback(self):
        try:
            if self.safe_playback_path():
                self.playback_path.unlink(missing_ok=True)
        except OSError:
            pass

    def save_playback(self, args):
        with self.lock:
            revision = args["revision"]
            if (args["accountGeneration"] != self.generation or revision <= self.playback_revision
                    or self.stopping.is_set() or not self.safe_playback_path()):
                return {}
            self.playback_revision = revision
            value = args.get("playback")
            if value is None:
                self.clear_playback()
            elif isinstance(value, dict) and 0 < len(value["songs"]) <= MAX_ITEMS:
                write_protected_json(self.playback_path,
                    {"version": 1, "account": self.url_cache.account, "playback": value}, MAX_LINE)
        return {}

    def disconnect(self, _):
        self.auth_cancel.set()
        self.stopping.set()  # Cancels any login currently awaiting user input.
        with self.auth_gate:
            with self.lock:
                self.auth = {}
                self.generation += 1
                self.export_page = None
                self.cache.clear()
                self.suggestion_cache.clear()
                self.suggestion_next_request = 0.0
                self.next_prefetch = None
                self.audio_prefix = None
                self.streams.clear()
                self.stream_keys.clear()
                self.url_cache.reset(self.auth)
                self.clear_playback()
                self.auth_path.unlink(missing_ok=True)
                generation = self.generation
            self.retire_resolvers(generation)
        self.stopping.clear()
        return self.status({})

    def cancel_signin(self, _):
        self.auth_cancel.set()
        return {}

    def signin(self, _):
        # A dedicated temporary profile never inspects the user's existing browser session.
        import tempfile
        import shutil
        import urllib.request
        import websocket
        from ytmusicapi.helpers import get_authorization
        with self.auth_gate:
            self.auth_cancel.clear()
            browser = browser_executable()
            if browser is None:
                raise RuntimeError("browser_unavailable")
            profile = tempfile.mkdtemp(prefix="ytmusic-login-", dir=self.root)
            process = None
            connection = None
            try:
                with socket.socket(socket.AF_INET, socket.SOCK_STREAM) as probe:
                    probe.bind(("127.0.0.1", 0))
                    port = probe.getsockname()[1]
                process = subprocess.Popen([str(browser), *browser_arguments(profile, port)],
                    stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
                deadline = time.monotonic() + 300
                while time.monotonic() < deadline and not self.stopping.is_set() and not self.auth_cancel.wait(.5):
                    if connection is None:
                        if process.poll() is not None:
                            raise RuntimeError("signin_window_closed")
                        try:
                            with urllib.request.urlopen(f"http://127.0.0.1:{port}/json/version", timeout=3) as response:
                                endpoint = json.load(response)["webSocketDebuggerUrl"]
                        except OSError:
                            continue
                        endpoint_uri = urlparse(endpoint)
                        if endpoint_uri.scheme != "ws" or endpoint_uri.hostname != "127.0.0.1" or endpoint_uri.port != port:
                            raise RuntimeError("invalid_browser_endpoint")
                        connection = websocket.create_connection(endpoint, timeout=3, suppress_origin=True)
                    connection.send(json.dumps({"id": 1, "method": "Storage.getCookies"}))
                    while True:
                        message = json.loads(connection.recv())
                        if message.get("id") == 1:
                            break
                    cookies = {c["name"]: c["value"] for c in message.get("result", {}).get("cookies", [])
                               if c.get("domain", "").lstrip(".") in {"youtube.com", "music.youtube.com"}}
                    sapisid = cookies.get("__Secure-3PAPISID") or cookies.get("SAPISID")
                    if not sapisid:
                        continue
                    headers = {"cookie": "; ".join(k + "=" + v for k, v in cookies.items()),
                               "origin": "https://music.youtube.com", "x-goog-authuser": "0",
                               "user-agent": "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 Chrome/131.0.0.0 Safari/537.36",
                               "authorization": get_authorization(sapisid + " https://music.youtube.com")}
                    # Prove the captured session can read a private collection before saving it.
                    try:
                        make_client(headers).get_library_playlists(limit=1)
                    except Exception:
                        continue
                    if self.stopping.is_set() or self.auth_cancel.is_set():
                        raise RuntimeError("signin_cancelled")
                    blob = protected(json.dumps(headers).encode("utf-8"))
                    temporary = self.auth_path.with_suffix(".tmp")
                    temporary.write_bytes(blob)
                    temporary.replace(self.auth_path)
                    with self.lock:
                        self.auth = headers
                        self.generation += 1
                        self.export_page = None
                        self.cache.clear()
                        self.suggestion_cache.clear()
                        self.suggestion_next_request = 0.0
                        self.next_prefetch = None
                        self.audio_prefix = None
                        self.streams.clear()
                        self.stream_keys.clear()
                        self.url_cache.reset(self.auth)
                        self.clear_playback()
                        generation = self.generation
                    self.retire_resolvers(generation)
                    return {"connected": True, "accountGeneration": generation}
                raise RuntimeError("signin_timeout")
            finally:
                if connection:
                    try:
                        connection.send(json.dumps({"id": 2, "method": "Browser.close"}))
                        connection.close()
                    except Exception:
                        pass
                if process:
                    try:
                        process.wait(timeout=5)
                    except subprocess.TimeoutExpired:
                        process.terminate()
                        try:
                            process.wait(timeout=3)
                        except subprocess.TimeoutExpired:
                            pass
                # Only the newly created, package-owned profile is eligible for deletion.
                shutil.rmtree(profile, ignore_errors=True)

    def search_suggestions(self, args):
        query = args.get("query", "")
        if not isinstance(query, str) or not 2 <= len(query.strip()) <= 96 or len(query) > 96 or any(ord(c) < 32 for c in query):
            return []
        query = query.strip()
        with self.lock:
            generation = self.generation
            if args.get("accountGeneration") != generation or self.stopping.is_set():
                return []
            key = (generation, query)
            cached = self.suggestion_cache.get(key)
            if cached and cached[0] > time.monotonic():
                return cached[1]
        # A cancelled host request may still be finishing in requests. Never
        # queue autocomplete behind it or occupy additional playback workers.
        if not self.suggestion_gate.acquire(blocking=False):
            return []
        try:
            with self.lock:
                if generation != self.generation or self.stopping.is_set() or time.monotonic() < self.suggestion_next_request:
                    return []
                self.suggestion_next_request = time.monotonic() + 1.0
                auth = dict(self.auth)
            try:
                values = make_client(auth, timeout=(2, 2)).get_search_suggestions(query)
                if not isinstance(values, list):
                    raise ValueError("invalid_suggestions")
                result, seen = [], set()
                for value in values[:32]:
                    if not isinstance(value, str) or not value.strip() or len(value) > 96 or any(ord(c) < 32 for c in value):
                        continue
                    if value.casefold() not in seen:
                        seen.add(value.casefold())
                        result.append(value)
                    if len(result) == 6:
                        break
            except Exception:
                with self.lock:
                    if generation == self.generation:
                        self.suggestion_next_request = time.monotonic() + 30.0
                return []  # Quiet local fallback; do not retry each keystroke.
            with self.lock:
                if generation != self.generation or self.stopping.is_set():
                    return []
                if len(self.suggestion_cache) >= 64 and key not in self.suggestion_cache:
                    self.suggestion_cache.pop(next(iter(self.suggestion_cache)))
                self.suggestion_cache[key] = (time.monotonic() + 300.0, result)
            return result
        finally:
            self.suggestion_gate.release()

    def export_collection(self, args):
        # Explicit collection transfer only. Never resolve audio or disturb
        # normal browsing, playback or the user's account.
        with self.lock:
            generation = self.generation
            if not self.auth or args.get("accountGeneration") != generation:
                raise ValueError("not_connected")
            scope = hashlib.sha256(("music-library:" + self.url_cache.account).encode()).hexdigest()[:32]
            kind = args.get("kind")
            if kind == "scope":
                return {"scope": scope}
            if args.get("scope") != scope:
                raise ValueError("account_changed")
            if kind == "continue":
                page = self.export_page
                if (not page or page[0] != generation or page[1] != args.get("ticket")
                        or time.monotonic() > page[2]):
                    raise ValueError("expired")
                _, ticket, _, tracks = page
                offset = args["offset"]
                if type(offset) is not int or not 0 < offset < len(tracks):
                    raise ValueError("invalid_page")
                if offset + 256 >= len(tracks):
                    self.export_page = None
                return {"ticket": ticket, "total": len(tracks), "tracks": tracks[offset:offset+256]}
            self.export_page = None
            client = make_client(dict(self.auth))
        key = args.get("key", "")
        if kind == "menu":
            playlists = client.get_library_playlists(limit=2001)
            albums = client.get_library_albums(limit=2001)
            choices = [{"id": "songs", "name": "Library songs"}, {"id": "likes", "name": "Liked music"}]
            for rows, prefix, field in ((playlists, "playlist.", "playlistId"), (albums, "album.", "browseId")):
                for row in rows[:2000]:
                    value = row.get(field)
                    if value and value != "LM" and len(value) < 245:
                        choices.append({"id": prefix + value, "name": str(row.get("title") or "Untitled")[:160]})
            result = {"choices": choices, "limited": len(playlists) > 2000 or len(albums) > 2000}
            if not self.is_current_session(generation):
                raise ValueError("account_changed")
            return result
        if kind != "tracks" or not isinstance(key, str) or len(key) > 256:
            raise ValueError("invalid_collection")
        album = ""
        reported = None
        if key == "songs":
            rows = client.get_library_songs(limit=20001, order="recently_added")
        else:
            if key == "likes":
                page = client.get_liked_songs(limit=20001)
            elif key.startswith("playlist."):
                page = client.get_playlist(key[9:], limit=20001)
            elif key.startswith("album."):
                page = client.get_album(key[6:])
                album = page.get("title") or ""
            else:
                raise ValueError("invalid_collection")
            # Album and playlist headers can both list more tracks than the
            # returned rows. An incomplete refresh must stay a separate copy.
            rows = page.get("tracks", [])
            if type(page.get("trackCount")) is int and page["trackCount"] > len(rows):
                reported = page["trackCount"]
        if len(rows) > 20000:
            raise ValueError("collection_limit")
        tracks = []
        for i, raw in enumerate(rows):
            entry = normalize(raw, "song") if isinstance(raw, dict) else None
            if not entry:
                tracks.append({"id": "missing-" + str(i), "title": "Unavailable YouTube Music entry",
                               "unavailable": True})
                continue
            release = raw.get("album")
            duration = raw.get("duration_seconds")
            tracks.append({"id": entry["id"], "title": entry["title"], "artist": entry["subtitle"][:160],
                           "album": str((release.get("name") if isinstance(release, dict) else "") or album)[:160],
                           "ms": int(duration * 1000) if isinstance(duration, (int, float)) and 0 <= duration <= 604800 else 0})
        ticket = secrets.token_hex(16)
        with self.lock:
            if self.generation != generation or self.stopping.is_set():
                raise ValueError("account_changed")
            if len(tracks) > 256:
                self.export_page = (generation, ticket, time.monotonic()+60, tracks)
        return {"ticket": ticket, "total": len(tracks), "tracks": tracks[:256], "reported": reported}

    def browse(self, args):
        kind, value = str(args.get("kind", "")), str(args.get("value", ""))
        if len(value) > 256:
            raise ValueError("invalid_query")
        key = kind + ":" + value
        with self.lock:
            generation = self.generation
            cached = self.cache.get(key)
            if kind != "radio" and cached and cached[0] > time.monotonic():
                return cached[1]
        client = self.client()
        if kind == "home":
            shelves = client.get_home(limit=6)
            # Stable ordering: promote this shelf while preserving provider order
            # among all other recommendations (and among any matching shelves).
            shelves = sorted(shelves, key=lambda shelf: str(shelf.get("title") or "").strip().casefold() != "mixed for you")
            entries = []
            for shelf in shelves:
                for entry in items(shelf.get("contents", [])):
                    entry["section"] = str(shelf.get("title") or "Recommendations")[:160]
                    entries.append(entry)
            result = {"title": "Home", "items": entries[:MAX_ITEMS]}
        elif kind == "search":
            if not value.strip():
                return {"title": "Search", "items": []}
            result = {"title": "Search results", "items": items(client.search(value[:96], limit=60))}
        elif kind == "library":
            readers = {"playlists": (client.get_library_playlists, "playlist"), "songs": (client.get_library_songs, "song"),
                       "albums": (client.get_library_albums, "album"), "artists": (client.get_library_artists, "artist")}
            reader, item_kind = readers[value]
            # The playlist endpoint has no order parameter. Other library
            # endpoints support a provider-side order before applying the limit.
            options = {"limit": MAX_ITEMS}
            if value != "playlists":
                options["order"] = "recently_added"
            result = {"title": "Your " + value, "items": items(reader(**options), item_kind)}
        elif kind == "playlist":
            page = client.get_playlist(value, limit=MAX_ITEMS)
            result = {"title": str(page.get("title", "Playlist"))[:160], "items": items(page.get("tracks"))}
        elif kind == "album":
            page = client.get_album(value)
            result = {"title": str(page.get("title", "Album"))[:160],
                      "items": items(page.get("tracks"), "song", fallback_artwork=artwork(page))}
        elif kind == "artist":
            page = client.get_artist(value)
            contents = [v for section in ("songs", "albums", "singles") for v in (page.get(section) or {}).get("results", [])]
            result = {"title": str(page.get("name", "Artist"))[:160], "items": items(contents)}
        elif kind == "radio" and VIDEO_ID.fullmatch(value):
            page = client.get_watch_playlist(videoId=value, radio=True, limit=100)
            result = {"title": "Song radio", "items": items(page.get("tracks"))}
        else:
            raise ValueError("invalid_page")
        with self.lock:
            if generation == self.generation and kind != "radio":
                if len(self.cache) >= 24:
                    self.cache.pop(next(iter(self.cache)))
                self.cache[key] = (time.monotonic() + 300, result)
        return result

    def song_like(self, args):
        video = args.get("videoId", "")
        if not isinstance(video, str) or not VIDEO_ID.fullmatch(video):
            raise ValueError("invalid_video")
        write = "liked" in args
        if write and not isinstance(args["liked"], bool):
            raise ValueError("invalid_rating")
        # Serialize rating requests only; playback and browsing keep their lanes.
        with self.rating_gate:
            with self.lock:
                generation = self.generation
                if not self.auth or args.get("accountGeneration") != generation:
                    raise RuntimeError("session_changed")
                auth = dict(self.auth)
            client = make_client(auth)
            if write:
                from ytmusicapi.models.content.enums import LikeStatus
                response = client.rate_song(video, LikeStatus.LIKE if args["liked"] else LikeStatus.INDIFFERENT)
                if not isinstance(response, dict) or "error" in response:
                    raise RuntimeError("rating_not_acknowledged")
                liked = args["liked"]
            else:
                page = client.get_watch_playlist(videoId=video, limit=1)
                track = next((track for track in page.get("tracks", []) if track.get("videoId") == video), {})
                rating = track.get("likeStatus")
                liked = rating == "LIKE" if rating in {"LIKE", "DISLIKE", "INDIFFERENT"} else None
            with self.lock:
                if generation != self.generation:
                    raise RuntimeError("session_changed")
                if write:
                    # Keep retained catalogue items fresh without a provider refetch.
                    for _, page in self.cache.values():
                        for item in page.get("items", []):
                            if item.get("kind") == "song" and item.get("id") == video:
                                item["liked"] = liked
            return {"liked": liked}

    def resolve(self, args, *, speculative=False, renew=None):
        video = str(args.get("videoId", ""))
        if not VIDEO_ID.fullmatch(video):
            raise ValueError("invalid_video")
        with self.lock:
            generation = self.generation
            renew_key = None
            if renew is not None:
                renew_key, previous = renew
                current = self.streams.get(renew_key)
                if current is None or current["generation"] != generation or current["video"] != video:
                    raise RuntimeError("session_changed")
                if current is not previous:
                    return {"url": self.local_url(renew_key)}
                current["expires"] = 0
                self.url_cache.remove(video)
            else:
                key = self.stream_keys.get(video)
                if args.get("refresh") is True:
                    self.url_cache.remove(video)
                    if key in self.streams:
                        self.streams[key]["expires"] = 0
                if args.get("refresh") is not True and key and self.streams.get(key, {}).get("expires", 0) > time.time() + StreamUrlCache.SAFETY_MARGIN:
                    return {"url": self.local_url(key)}
                cached = self.url_cache.get(video)
                if cached is not None:
                    return self.register_stream(video, cached, generation)
            auth = dict(self.auth)
            identity = (generation, video)
            pending = self.resolving.get(identity)
            owner = pending is None
            if owner:
                pending = concurrent.futures.Future()
                self.resolving[identity] = pending
        if not owner:
            # A foreground selection joins its in-flight prefetch instead of
            # repeating YouTube requests and the JavaScript signature solver.
            return pending.result(timeout=40)
        try:
            result = self.resolve_uncached(video, auth, generation, speculative=speculative, key=renew_key)
            pending.set_result(result)
            return result
        except Exception as error:
            pending.set_exception(error)
            raise
        finally:
            with self.lock:
                if self.resolving.get(identity) is pending:
                    del self.resolving[identity]

    def resolve_uncached(self, video, auth, generation, *, speculative=False, key=None):
        from yt_dlp.utils import DownloadError
        lane = self.prefetch_resolver if speculative else self.foreground_resolver
        try:
            info = lane.extract(video, auth, generation, self.is_current_session)
        except DownloadError as error:
            raise StreamUnavailableError() from error
        url = str(info.get("url", ""))
        if not valid_stream_url(url):
            raise StreamUnavailableError()
        now = time.time()
        headers = {k: v for k, v in info.get("http_headers", {}).items() if k.lower() in StreamUrlCache.HEADER_NAMES}
        stream = {"url": url, "headers": headers, "expires": stream_expiry(url, now) or now + 900}
        with self.lock:
            if not self.is_current_session(generation):
                raise RuntimeError("session_changed")
            self.url_cache.put(video, stream)
            return self.register_stream(video, stream, generation, key)

    def register_stream(self, video, stream, generation, key=None):
        # Called under the service lock. Restarted helpers always mint fresh
        # loopback handles; only the signed upstream URL is persisted.
        if not self.is_current_session(generation):
            raise RuntimeError("session_changed")
        key = key or secrets.token_urlsafe(24)
        if key not in self.streams and len(self.streams) >= 32:
            self.streams.pop(next(iter(self.streams)))
        self.streams[key] = dict(stream, video=video, generation=generation)
        self.stream_keys[video] = key
        if len(self.stream_keys) > 64:
            self.stream_keys.pop(next(iter(self.stream_keys)))
        return {"url": self.local_url(key)}

    def local_url(self, key):
        return f"http://127.0.0.1:{self.server.server_port}/{self.secret}/{key}"

    def create_server(self):
        service = self
        class Handler(http.server.BaseHTTPRequestHandler):
            def log_message(self, *_): pass
            def allow_player(self):
                # Only the trusted local RPC handshake can set this origin.
                # Never mirror a request header or accept arbitrary web pages.
                with service.lock:
                    origin = service.player_origin
                if origin and self.headers.get("Origin") == origin:
                    self.send_header("Access-Control-Allow-Origin", origin)
            def do_GET(self):
                import requests
                parts = self.path.split("/")
                if len(parts) != 3 or not secrets.compare_digest(parts[1], service.secret):
                    self.send_error(404)
                    return
                with service.lock:
                    stream = service.streams.get(parts[2])
                    prefix = service.audio_prefix
                if not stream:
                    self.send_error(404)
                    return
                requested_range = self.headers.get("Range", "")
                if prefix is not None and prefix[0] is stream and stream["expires"] > time.time():
                    # Chromium reads seekable media in byte ranges. Supply the warm
                    # range immediately; later ranges use the ordinary streaming path.
                    match = re.fullmatch(r"bytes=(\d{1,18})-(\d{0,18})", requested_range)
                    if match:
                        start = int(match[1])
                        data, total, content_type = prefix[1:]
                        end = min(int(match[2]) if match[2] else total - 1, len(data) - 1)
                        if start <= end:
                            self.send_response(206)
                            self.send_header("Content-Type", content_type)
                            self.send_header("Content-Range", f"bytes {start}-{end}/{total}")
                            self.send_header("Content-Length", str(end - start + 1))
                            self.send_header("Accept-Ranges", "bytes")
                            self.send_header("Cache-Control", "no-store")
                            self.allow_player()
                            self.end_headers()
                            self.wfile.write(data[start:end + 1])
                            return
                try:
                    for attempt in range(2):
                        headers = dict(stream["headers"])
                        if requested_range and re.fullmatch(r"bytes=\d*-\d*", requested_range):
                            headers["Range"] = requested_range
                        with requests.get(stream["url"], headers=headers, stream=True, timeout=(8, 15), allow_redirects=False) as response:
                            if response.status_code in (401, 403, 404, 410) and attempt == 0:
                                pass  # Close the rejected response before resolving again.
                            elif response.status_code not in (200, 206):
                                if response.status_code in (401, 403, 404, 410):
                                    with service.lock:
                                        if stream["generation"] == service.generation:
                                            stream["expires"] = 0
                                            service.url_cache.remove(stream["video"])
                                self.send_error(502)
                                return
                            else:
                                self.send_response(response.status_code)
                                for name in ("Content-Type", "Content-Length", "Content-Range", "Accept-Ranges"):
                                    if name in response.headers:
                                        self.send_header(name, response.headers[name])
                                self.allow_player()
                                self.send_header("Cache-Control", "no-store")
                                self.end_headers()
                                for chunk in response.iter_content(65536):
                                    if service.stopping.is_set(): break
                                    self.wfile.write(chunk)
                                return
                        result = service.resolve({"videoId": stream["video"]}, renew=(parts[2], stream))
                        resolved_key = result["url"].rsplit("/", 1)[-1]
                        with service.lock:
                            refreshed = service.streams[resolved_key]
                            if (service.streams.get(parts[2]) is stream and
                                    refreshed["generation"] == stream["generation"]):
                                service.streams[parts[2]] = refreshed
                            stream = refreshed
                except Exception:
                    # Provider exceptions can contain signed URLs; do not log them.
                    self.close_connection = True
        server = http.server.ThreadingHTTPServer(("127.0.0.1", 0), Handler)
        server.daemon_threads = True
        return server

    def handle(self, method, args):
        if method == "player_origin":
            origin = args.get("origin")
            if not isinstance(origin, str) or not re.fullmatch(r"https://app-[0-9a-f]{32}\.widgetrail\.internal", origin):
                return {"accepted": False}
            with self.lock:
                if self.player_origin is None:
                    self.player_origin = origin
                return {"accepted": self.player_origin == origin}
        if method == "prefetch":
            # One speculative track cannot occupy foreground request workers.
            with self.lock:
                video = args.get("videoId")
                if isinstance(video, str) and VIDEO_ID.fullmatch(video) and not self.stopping.is_set():
                    self.next_prefetch = video
                    if self.prefetch_work is None or self.prefetch_work.done():
                        self.prefetch_work = self.prefetch.submit(self.drain_prefetch)
            return {}
        if method not in {"status", "save_playback", "signin", "cancel_signin", "disconnect", "browse", "resolve", "song_like", "search_suggestions", "export_collection"}:
            raise ValueError("unknown_method")
        return getattr(self, method)(args)

    def drain_prefetch(self):
        # Rapid skips replace the pending choice. Never queue an extraction per skip.
        while True:
            with self.lock:
                video, self.next_prefetch = self.next_prefetch, None
                if video is None or self.stopping.is_set():
                    self.prefetch_work = None
                    return
            self.safe_prefetch({"videoId": video})

    def safe_prefetch(self, args):
        try:
            import requests
            result = self.resolve(args, speculative=True)
            key = result["url"].rsplit("/", 1)[-1]
            with self.lock:
                stream = self.streams.get(key)
                if stream is None or (self.audio_prefix is not None and self.audio_prefix[0] is stream):
                    return
            limit = 256 * 1024
            headers = {**stream["headers"], "Range": f"bytes=0-{limit - 1}", "Accept-Encoding": "identity"}
            with requests.get(stream["url"], headers=headers, stream=True, timeout=(4, 5), allow_redirects=False) as response:
                if response.status_code != 206 or response.headers.get("Content-Encoding", "identity") != "identity":
                    return
                span = re.fullmatch(r"bytes 0-(\d{1,18})/(\d{1,18})", response.headers.get("Content-Range", ""))
                if not span:
                    return
                size, total = int(span[1]) + 1, int(span[2])
                if not 0 < size == min(limit, total):
                    return
                data = response.raw.read(size)
                if len(data) != size:
                    return
                content_type = response.headers.get("Content-Type", "application/octet-stream")
                if len(content_type) > 256 or not content_type.isprintable():
                    return
            with self.lock:
                if self.streams.get(key) is stream and not self.stopping.is_set():
                    self.audio_prefix = (stream, data, total, content_type)
        except Exception:
            # A speculative read never fails the playing track.
            pass

    def close(self):
        self.auth_cancel.set()
        self.stopping.set()
        self.retire_resolvers()
        self.server.shutdown()
        self.server.server_close()
        self.prefetch.shutdown(wait=False, cancel_futures=True)


def main():
    # Python's isolated mode does not add the script's directory to sys.path.
    root = Path(os.environ["LOCALAPPDATA"]) / "WidgetRail" / "applications" / "widgetrail.samples.ytmusic"
    service = MusicService(root)
    gate = threading.Lock()
    capacity = threading.BoundedSemaphore(12)
    output = sys.stdout
    sys.stdout = sys.stderr  # Third-party prints must never enter the protocol stream.
    def reply(value):
        encoded = json.dumps(value, ensure_ascii=True, separators=(",", ":"))
        if len(encoded) > MAX_LINE:
            encoded = json.dumps({"id": value.get("id"), "error": "response_too_large"})
        with gate:
            output.write(encoded + "\n")
            output.flush()
    def execute(request):
        try:
            reply({"id": request["id"], "result": service.handle(request["method"], request.get("args") or {})})
        except StreamUnavailableError:
            reply({"id": request.get("id"), "error": "stream_unavailable"})
        except Exception:
            reply({"id": request.get("id"), "error": "request_failed"})
        finally:
            capacity.release()
    pool = concurrent.futures.ThreadPoolExecutor(max_workers=4)
    try:
        while True:
            line = sys.stdin.readline(MAX_LINE + 1)
            if not line: break
            if len(line) > MAX_LINE: break
            request = json.loads(line)
            if not isinstance(request, dict) or not isinstance(request.get("id"), int): break
            if capacity.acquire(blocking=False): pool.submit(execute, request)
            else: reply({"id": request["id"], "error": "busy"})
    finally:
        service.close()
        pool.shutdown(wait=False, cancel_futures=True)


if __name__ == "__main__":
    main()
