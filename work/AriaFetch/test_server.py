from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from urllib.parse import parse_qs, urlparse
import json
import socket
import threading
import time

DATA = bytes(range(256)) * (128 * 1024)  # 32 MiB, deterministic for integrity checks
LOCK = threading.Lock()
ACTIVE = {}
PEAK = 0
REQUESTS = 0
FLAKY_REQUESTS = 0
ROTATION = 1
INTERRUPT_MODE = True
INTERRUPTS_BY_BLOCK = {}


class Handler(BaseHTTPRequestHandler):
    protocol_version = "HTTP/1.1"

    def log_message(self, *_):
        pass

    def do_GET(self):
        global PEAK, REQUESTS, FLAKY_REQUESTS, ROTATION, INTERRUPT_MODE
        parsed = urlparse(self.path)
        query = parse_qs(parsed.query)
        if parsed.path == "/metrics":
            with LOCK:
                data = json.dumps({"peak_jobs": PEAK, "active_jobs": sorted(k for k, v in ACTIVE.items() if v), "requests": REQUESTS, "flaky_requests": FLAKY_REQUESTS, "rotation": ROTATION}).encode()
            self.send_response(200)
            self.send_header("Content-Type", "application/json")
            self.send_header("Content-Length", str(len(data)))
            self.end_headers()
            self.wfile.write(data)
            return
        if parsed.path == "/rotate-toggle":
            with LOCK:
                ROTATION += 1
                data = json.dumps({"rotation": ROTATION}).encode()
            self.send_response(200)
            self.send_header("Content-Length", str(len(data)))
            self.end_headers()
            self.wfile.write(data)
            return
        if parsed.path == "/interrupt-toggle":
            with LOCK:
                INTERRUPT_MODE = False
            self.send_response(200)
            self.send_header("Content-Length", "0")
            self.end_headers()
            return
        if parsed.path == "/notfound":
            self.send_error(404, "test missing")
            return
        if parsed.path == "/flaky":
            with LOCK:
                FLAKY_REQUESTS += 1
                flaky_request = FLAKY_REQUESTS
            if flaky_request <= 2:
                self.send_error(503, "temporary test failure")
                return
            parsed = parsed._replace(path="/range")
            query = parse_qs(parsed.query)
        if parsed.path == "/redirect":
            self.send_response(302)
            self.send_header("Location", "/range?name=redirect.bin&size=2097152")
            self.send_header("Content-Length", "0")
            self.end_headers()
            return
        if parsed.path == "/redirect-userinfo":
            self.send_response(302)
            self.send_header("Location", "http://probe:blocked@127.0.0.1:8765/single?name=credential-leak.bin&size=64")
            self.send_header("Content-Length", "0")
            self.end_headers()
            return
        if parsed.path == "/empty":
            if self.headers.get("Range"):
                self.send_response(416)
                self.send_header("Content-Range", "bytes */0")
                self.send_header("Content-Length", "0")
                self.end_headers()
            else:
                self.send_response(200)
                self.send_header("Content-Length", "0")
                self.end_headers()
            return

        mode = parsed.path.strip("/")
        size = min(int(query.get("size", [str(len(DATA))])[0]), len(DATA))
        payload = DATA[:size]
        name = query.get("name", [mode + ".bin"])[0]
        if mode == "rotate":
            with LOCK:
                version = ROTATION
            payload = DATA[:size] if version % 2 else bytes(value ^ 255 for value in DATA[:size])
        else:
            version = 0
        if mode == "unsafe":
            name = "../../escape.exe"

        slot = query.get("slot", [""])[0]
        if slot:
            with LOCK:
                REQUESTS += 1
                ACTIVE[slot] = ACTIVE.get(slot, 0) + 1
                PEAK = max(PEAK, sum(1 for value in ACTIVE.values() if value))
        try:
            if mode == "single" or mode == "nosize":
                self.send_response(200)
                self.send_header("Content-Disposition", f'attachment; filename="{name}"')
                self.send_header("Accept-Ranges", "none")
                if mode == "single":
                    self.send_header("Content-Length", str(size))
                else:
                    self.send_header("Connection", "close")
                    self.close_connection = True
                self.end_headers()
                self._write_payload(payload, slow=False)
                return

            range_header = self.headers.get("Range")
            start, end = 0, size - 1
            status = 200
            if range_header and mode != "ignore-range":
                try:
                    bounds = range_header.removeprefix("bytes=").split("-")
                    start = int(bounds[0])
                    end = min(int(bounds[1]) if bounds[1] else size - 1, size - 1)
                except (ValueError, IndexError):
                    self.send_error(400)
                    return
                if start >= size:
                    self.send_response(416)
                    self.send_header("Content-Range", f"bytes */{size}")
                    self.send_header("Content-Length", "0")
                    self.end_headers()
                    return
                status = 206
            body = payload[start:end + 1]
            self.send_response(status)
            self.send_header("Content-Type", "application/octet-stream")
            self.send_header("Content-Disposition", f'attachment; filename="{name}"')
            self.send_header("Accept-Ranges", "bytes")
            self.send_header("ETag", f'"{mode}-{version}-{size}-{name}"')
            self.send_header("Content-Length", str(len(body)))
            if status == 206:
                self.send_header("Content-Range", f"bytes {start}-{end}/{size}")
            self.end_headers()
            if mode == "interrupt" and range_header and start < end:
                segments = max(2, int(query.get("segments", ["8"])[0]))
                block_size = (size + segments - 1) // segments
                block = start // block_size
                with LOCK:
                    interrupt = INTERRUPT_MODE and INTERRUPTS_BY_BLOCK.get(block, 0) < 4
                    if interrupt:
                        INTERRUPTS_BY_BLOCK[block] = INTERRUPTS_BY_BLOCK.get(block, 0) + 1
                if interrupt:
                    self.wfile.write(body[:min(128 * 1024, len(body))])
                    self.wfile.flush()
                    self.close_connection = True
                    try:
                        self.connection.shutdown(socket.SHUT_RDWR)
                    except OSError:
                        pass
                    self.connection.close()
                    return
            self._write_payload(body, slow=mode == "slow" or (mode == "rotate" and query.get("slow", [""])[0] == "1"))
        except (BrokenPipeError, ConnectionResetError):
            pass
        finally:
            if slot:
                with LOCK:
                    ACTIVE[slot] -= 1

    def _write_payload(self, data, slow):
        step = 128 * 1024
        for pos in range(0, len(data), step):
            self.wfile.write(data[pos:pos + step])
            if slow:
                self.wfile.flush()
                time.sleep(0.035)


ThreadingHTTPServer(("127.0.0.1", 8765), Handler).serve_forever()
