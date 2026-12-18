"""Stands in for X-Ray's endpoint. Records when each request arrived, its headers and whether it holds a secret."""
import gzip, http.server, json, sys, time
class H(http.server.BaseHTTPRequestHandler):
    def do_POST(self):
        b = self.rfile.read(int(self.headers["Content-Length"]))
        if self.headers.get("Content-Encoding") == "gzip": b = gzip.decompress(b)
        print(json.dumps({"at": time.time(), "path": self.path, "bytes": len(b), "type": self.headers["Content-Type"],
            "signed": (self.headers.get("Authorization") or "none").split("Signature=")[0], "group": self.headers.get("x-aws-log-group"),
            "stream": self.headers.get("x-aws-log-stream"),
            "has_root_span": b"GET /check" in b, "has_database_span": b"postgresql" in b, "leaks_key": b"SECRET-KEY" in b, "leaks_owner": b"SECRET-OWNER" in b}), flush=True)
        self.send_response(200); self.send_header("Content-Length", "0"); self.end_headers()
    def log_message(self, *a): pass
http.server.ThreadingHTTPServer(("0.0.0.0", 4399), H).serve_forever()
