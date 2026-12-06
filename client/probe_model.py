#coding:gbk
# QMT-SMC junzhi probe v2 (pure ASCII, paste-safe). Read-only, no orders.
# ENV + HTTP egress now run at MODULE IMPORT (top level) -> captured even if
# junzhi only compiles/loads the file and never calls init()/handlebar().
# ctx-dependent checks (market data, account/position fields) run in handlebar.
# Output (multi-path fallback, first writable wins):
#   %USERPROFILE%\qmt_smc_logs\junzhi_probe.txt
#   D:\junzhi_probe.txt
#   <cwd>\junzhi_probe.txt
# NOTE: the server listens on port 8899 by default.
# A 404 from /ping or /echo still proves egress works (socket connected + HTTP reply).

import os
import sys
import time

_ACCID = ""   # FILL: broker fund account to dump ACCOUNT/POSITION m_ fields

_OUT_CANDIDATES = [
    os.path.join(os.path.expanduser("~"), "qmt_smc_logs", "junzhi_probe.txt"),
    r"D:\junzhi_probe.txt",
]
_ACTIVE = None

_PROBE_HOST = "127.0.0.1"
_PROBE_PORT = 8899
_PROBE_URL = "http://%s:%d" % (_PROBE_HOST, _PROBE_PORT)

_MTF_SAMPLE = 200
_MTF_PERIODS = (("1d", 60), ("1h", 120), ("15m", 200))
_ALL_A = "\u6caa\u6df1A\u80a1"   # "All A-share" sector, \u-escaped to keep source pure ASCII


def _cwd():
    try:
        return os.getcwd()
    except Exception:
        return "?"


def _paths():
    ps = list(_OUT_CANDIDATES)
    try:
        ps.append(os.path.join(os.getcwd(), "junzhi_probe.txt"))
    except Exception:
        pass
    return ps


def _try_write(path, text, mode):
    try:
        d = os.path.dirname(path)
        if d and not os.path.isdir(d):
            os.makedirs(d)
        with open(path, mode) as f:
            f.write(text)
        return True
    except Exception as e:
        try:
            print("PROBE WRITE FAIL %s : %r" % (path, e))
        except Exception:
            pass
        return False


def _w(title, obj=""):
    global _ACTIVE
    line = "\n===== %s =====\n%s\n" % (title, str(obj)[:3000])
    try:
        print(line)
    except Exception:
        pass
    if _ACTIVE is not None and _try_write(_ACTIVE, line, "a"):
        return
    for p in _paths():
        if _try_write(p, line, "a"):
            _ACTIVE = p
            return


def _reset():
    global _ACTIVE
    header = "XBYFUND-A probe log  %s\n" % time.strftime("%Y-%m-%d %H:%M:%S")
    for p in _paths():
        if _try_write(p, header, "w"):
            _ACTIVE = p
            try:
                print("PROBE LOG -> %s ; cwd=%s" % (p, _cwd()))
            except Exception:
                pass
            return
    try:
        print("PROBE LOG: NO writable path; cwd=%s candidates=%s" % (_cwd(), _paths()))
    except Exception:
        pass


def _http_probe():
    import socket
    try:
        s = socket.create_connection((_PROBE_HOST, _PROBE_PORT), timeout=3); s.close()
        _w("HTTP-1 socket connect", "OK - port reachable, socket not blocked")
    except Exception as e:
        _w("HTTP-1 socket connect", "FAIL: %r (is stub running? if yes -> junzhi blocks sockets)" % (e,))
    try:
        import urllib.request, urllib.error
        t0 = time.time()
        try:
            body = urllib.request.urlopen(_PROBE_URL + "/ping", timeout=5).read().decode("utf-8", "ignore")
            _w("HTTP-2 urllib GET /ping", "OK %dms: %s" % (int((time.time()-t0)*1000), body[:200]))
        except urllib.error.HTTPError as he:
            # Any HTTP status (even 404 from the real XbyFund server) proves egress works.
            _w("HTTP-2 urllib GET /ping", "EGRESS OK (HTTP %s in %dms; reachable - stub not needed)"
               % (he.code, int((time.time()-t0)*1000)))
    except Exception as e:
        _w("HTTP-2 urllib GET /ping", "FAIL: %r" % (e,))
    try:
        import urllib.request, json as _json
        payload = _json.dumps({"hello": "junzhi", "ts": int(time.time()*1000)}).encode("utf-8")
        req = urllib.request.Request(_PROBE_URL + "/echo", data=payload, headers={"Content-Type": "application/json"})
        resp = urllib.request.urlopen(req, timeout=5).read().decode("utf-8", "ignore")
        _w("HTTP-3 urllib POST /echo", "OK: %s" % resp[:300])
    except Exception as e:
        _w("HTTP-3 urllib POST /echo", "FAIL: %r" % (e,))
    try:
        import requests
        r = requests.get(_PROBE_URL + "/ping", timeout=5)
        _w("HTTP-4 requests GET /ping", "OK %d: %s" % (r.status_code, r.text[:200]))
    except ImportError:
        _w("HTTP-4 requests lib", "NOT INSTALLED (urllib works; requests optional)")
    except Exception as e:
        _w("HTTP-4 requests GET /ping", "FAIL: %r" % (e,))


# ---------------------------------------------------------------------------
# MODULE IMPORT: runs even on a compile/load-only run. ENV + HTTP egress here
# so the architecture-critical P0 (can junzhi reach the server?) is answered
# regardless of whether junzhi ever calls init()/handlebar().
# ---------------------------------------------------------------------------
_reset()
_w("BOOT module import", "time=%s cwd=%s" % (time.strftime("%Y-%m-%d %H:%M:%S"), _cwd()))
_w("ENV python version", sys.version)
_w("ENV sys.executable", getattr(sys, "executable", "?"))
_w("ENV os.getcwd", _cwd())
_w("ENV sys.path[:5]", sys.path[:5])
_w("ENV PYTHONPATH", os.environ.get("PYTHONPATH", "(unset)"))
_w("P0 HTTP egress target", "%s (real XbyFund.exe; 404 from /ping is fine = reachable)" % _PROBE_URL)
try:
    _http_probe()
except Exception as e:
    _w("HTTP probe error", e)
_w("BOOT done", "ENV+HTTP captured at import; init()/handlebar() add market+account if junzhi drives bars")


def _mtf_probe(ctx):
    try:
        univ = list(ctx.get_stock_list_in_sector(_ALL_A))
    except Exception as e:
        _w("MTF get universe FAIL", e); return
    batch = univ[:_MTF_SAMPLE]
    _w("MTF sample", "universe=%d, timing first %d" % (len(univ), len(batch)))
    for period, cnt in _MTF_PERIODS:
        try:
            t0 = time.time()
            d = ctx.get_market_data_ex(["open", "high", "low", "close", "volume"], batch, period=period, count=cnt)
            ms = int((time.time()-t0)*1000)
            n_ok = sum(1 for v in d.values() if v is not None and len(v) > 0) if isinstance(d, dict) else 0
            est = ms * (len(univ) / float(max(len(batch), 1)))
            _w("MTF %s x%d count=%d" % (period, len(batch), cnt),
               "%dms, data_ok=%d -> full market(%d) approx %.1fs" % (ms, n_ok, len(univ), est/1000.0))
        except Exception as e:
            _w("MTF %s FAIL" % period, e)


def init(ContextInfo):
    ContextInfo.done = False
    _w("init() CALLED", "junzhi IS driving the strategy (good)")
    if _ACCID and _ACCID != "FILL_YOUR_ACCOUNT":
        try: ContextInfo.set_account(_ACCID)
        except Exception: pass


def handlebar(ContextInfo):
    if getattr(ContextInfo, "done", False):
        return
    ContextInfo.done = True
    _w("handlebar() CALLED", "running ctx-dependent probes once")
    try:
        _mtf_probe(ContextInfo)
        try:
            univ = ContextInfo.get_stock_list_in_sector(_ALL_A)
            _w("universe count/sample", (len(univ), list(univ)[:5]))
        except Exception as e:
            _w("get_stock_list_in_sector FAIL", e)
        try:
            _w("industry SW 600000.SH", get_industry_name_of_stock("SW", "600000.SH"))  # noqa
            _w("industry SW 000001.SZ", get_industry_name_of_stock("SW", "000001.SZ"))  # noqa
        except Exception as e:
            _w("get_industry_name_of_stock FAIL/NA", e)
        try:
            d = ContextInfo.get_market_data_ex(["open", "high", "low", "close", "volume"], ["600519.SH"], period="15m", count=3)
            df = d.get("600519.SH") if isinstance(d, dict) else None
            _w("market_data 600519.SH 15m (cols/index)", None if df is None else (list(df.columns), list(df.index)[:3]))
        except Exception as e:
            _w("get_market_data_ex FAIL", e)
        for idx in ["801780.SH", "801780.SI", "000300.SH"]:
            try:
                d = ContextInfo.get_market_data_ex(["close"], [idx], period="1d", count=2)
                df = d.get(idx) if isinstance(d, dict) else None
                _w("index available? %s" % idx, None if df is None else len(df))
            except Exception as e:
                _w("index %s FAIL" % idx, e)
        if _ACCID and _ACCID != "FILL_YOUR_ACCOUNT":
            try:
                acc = get_trade_detail_data(_ACCID, "STOCK", "ACCOUNT")  # noqa
                if acc: _w("ACCOUNT m_ fields", [a for a in dir(acc[0]) if a.startswith("m_")])
            except Exception as e:
                _w("ACCOUNT query FAIL", e)
            try:
                pos = get_trade_detail_data(_ACCID, "STOCK", "POSITION")  # noqa
                _w("POSITION count", len(pos))
                if pos: _w("POSITION m_ fields", [a for a in dir(pos[0]) if a.startswith("m_")])
            except Exception as e:
                _w("POSITION query FAIL", e)
        _w("probe done (handlebar)", "OK")
    except Exception as e:
        _w("handlebar top-level error", e)
