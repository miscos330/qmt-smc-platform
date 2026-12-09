#coding:gbk
# QMT-SMC junzhi strong client -- VERSION 2026.12.06.224
# (bump VERSION below on EVERY master change; WEB shows each account's version
#  so you can spot which clients still run an old paste and need re-pasting.)

import os
import sys
import time
import json
import hmac
import hashlib
import base64

# --- broker module-MD5 manifest (log each module file's md5 BEFORE socket) ---
# JunZhi/QMT brokers gate imports via a whitelist keyed by the MODULE FILE's md5:
# only library files whose md5 is registered may be imported. A freshly-onboarded
# terminal can miss 'socket' (this client's CORE HTTP transport to the C# server),
# aborting load ("ImportError: Forbidden: Module<socket> not in whitelist!").
# So we locate every module this client uses ON DISK and print name+path+md5 to the
# JunZhi log -- WITHOUT importing them, so even a blocked module (socket) is hashed
# (open() reads the .py directly; the import whitelist does not gate file reads).
# The operator submits these module md5s to the broker for whitelisting. ASCII-only
# so the source stays byte-stable regardless of gbk/utf-8 save.
_XBY_MODS = ["os", "sys", "time", "json", "hmac", "hashlib",
             "base64", "socket", "math", "datetime"]
def _xby_mod_file(name):
    # Find a module's ON-DISK file without importing it (so a blocked module like
    # socket is still hashed). Covers pure-python (.py / package __init__.py) AND
    # compiled C-extensions (.pyd/.so, incl. version-tagged like math.cp36-win_amd64.pyd
    # -- e.g. JunZhi's 'math' is math.pyd, not builtin). Searches sys.path plus the
    # interpreter Lib / DLLs / lib-dynload dirs. Returns ("built-in", None) for modules
    # compiled into the interpreter (no separate file -> no md5, not whitelistable).
    try:
        if name in getattr(sys, "builtin_module_names", ()):
            return "built-in", None
    except Exception:
        pass
    dirs = []
    try:
        dirs += [d for d in (getattr(sys, "path", []) or []) if d]
    except Exception:
        pass
    for _attr in ("prefix", "base_prefix", "exec_prefix"):
        try:
            _p = getattr(sys, _attr, None)
            if _p:
                dirs.append(os.path.join(_p, "Lib"))
                dirs.append(os.path.join(_p, "DLLs"))
                dirs.append(os.path.join(_p, "Lib", "lib-dynload"))
        except Exception:
            pass
    def _hash(p):
        with open(p, "rb") as fh:
            return hashlib.md5(fh.read()).hexdigest()
    _exts = (".pyd", ".so")
    seen = set()
    for d in dirs:
        if not d or d in seen:
            continue
        seen.add(d)
        for cand in (os.path.join(d, name + ".py"),
                     os.path.join(d, name, "__init__.py"),
                     os.path.join(d, name + ".pyd"),
                     os.path.join(d, name + ".so")):
            try:
                if os.path.isfile(cand):
                    return cand, _hash(cand)
            except Exception:
                continue
        # version-tagged compiled ext: <name>.<tag>.pyd / <name>.<tag>.so
        try:
            for fn in os.listdir(d):
                if fn.startswith(name + ".") and fn.endswith(_exts):
                    cand = os.path.join(d, fn)
                    if os.path.isfile(cand):
                        return cand, _hash(cand)
        except Exception:
            continue
    return None, None
try:
    for _m in _XBY_MODS:
        try:
            _fp, _md5 = _xby_mod_file(_m)
            if _fp == "built-in":
                print("XBY MOD-MD5 %s file=built-in md5=none(compiled into python)" % _m)
            elif _fp:
                print("XBY MOD-MD5 %s file=%s md5=%s" % (_m, _fp, _md5))
            else:
                print("XBY MOD-MD5 %s file=- md5=notfound" % _m)
        except Exception as _e:
            print("XBY MOD-MD5 %s error=%r" % (_m, _e))
except Exception as _e:
    print("XBY MOD-MD5 report fail: %r" % _e)
try:
    import socket
except ImportError as _e:
    print("XBY MODULE-BLOCKED: socket not in broker Python-lib whitelist -> submit "
          "the socket module md5 shown above to the broker (JunHong/XunTou QMT admin) "
          "for whitelisting. err=%r" % _e)
    raise
import math

# ---------------------------------------------------------------------
# 0. USER CONFIG  (edit these; everything else is auto)
# ---------------------------------------------------------------------
VERSION = "2026.12.06.224"    # master version (date.seq). Reported on register ->
                              # clients.client_version -> WEB. Bump on EVERY change so
                              # multi-account paste-staleness is visible. Keep in sync
                              # with the header comment above. Sortable (date-prefixed)
                              # -> WEB flags any account below the fleet max as outdated.
LIVE_TRADING = True           # master broker kill-switch (real orders on/off). Default ON
                              # per user 2026-06-24 (go-live). STILL gated downstream by
                              # cfg.running AND cfg.authorized (server-controlled) + the
                              # GUI checkbox via _param_bool -> three independent locks.
BACKTEST     = False          # True = run inside JunZhi HISTORICAL backtest: act on
                              # EVERY replayed bar (is_last_bar=False) and place real
                              # passorder fills so the backtest report shows trades.
                              # Keep False for live/sim-realtime (acts on forming bar).
BACKTEST_ACCID = "testS"      # virtual backtest account id (QMT backtest accepts any
                              # string; queried/ordered instead of the real JUNZHI_ACCID
                              # so backtest starts flat, not on the real holdings).
BACKTEST_PRINCIPAL = 1000000.0  # THEORETICAL principal for backtest buy sizing. JunZhi's
                              # backtest virtual-account query (get_trade_detail_data on
                              # testS) often returns empty / 0 available cash under the
                              # "model research -> backtest" path, which would size every
                              # buy to 0 shares (no orders). Signals are theoretical on a
                              # fixed 100w book, so backtest buys size off THIS, not the
                              # broker account; JunZhi's own backtest report does the real
                              # cash/position accounting once passorder fills. Also written
                              # to ContextInfo.capital in init to FUND the backtest account.
BACKTEST_POS_RATIO = 0.10     # backtest: each buy = this share of capital (10% -> 100k on a
                              # 1,000,000 book). User rule: 100w principal, 10% per order.
BACKTEST_POOL = ["600519.SH"]   # single-stock demo pool for signal comparison vs WEB history.
_BACKTEST_POOL_FULL = ["600519.SH", "601318.SH", "000333.SZ", "300750.SZ", "688981.SH"]
                              # demo backtest stock pool (replace with your own symbols).
                              # In REAL backtest mode the real broker account is sandboxed
                              # (get_trade_detail_data returns nothing), so _real_held_symbols
                              # is empty -> use this fixed pool as the universe to scan/replay.
_BT_END = [None]              # current backtest bar end_time 'YYYYMMDDHHMMSS'; md_ex
                              # passes it (+subscribe=False) so get_market_data_ex returns
                              # data UP TO the replay bar (windowed), not the latest.
BACKTEST_RELAX_GATES = False  # BACKTEST only: bypass the ENTRY gates (mkt D1/buyable,
                              # stock D1, 60m MA, daily MA) so the structural strategy
                              # entries (swing CHoCH / first BOS) actually fire and the
                              # order/slice/stop pipeline can be validated. Set False to
                              # backtest WITH the full gates. (M15 confirm is always
                              # skipped in backtest -- intraday 15m is unreliable there.)

SERVER_IP    = "127.0.0.1"    # server IP / domain (prefer WireGuard / TLS tunnel for remote)
SERVER_PORT  = 8899           # server port (integer)
SERVER_ACCT  = ""             # FILL: server-side account (= customer account)
TRADING_PWD  = ""             # FILL: trading password (HMAC key source; NEVER commit real value)
ACCESS_KEY   = ""             # FILL: global anti-CC X-Access-Key shown in server console

JUNZHI_ACCID = ""             # FILL: broker fund account id; leave "" to skip live orders
                              # and account/position queries (scan + report still run).
ACCOUNT_TYPE = 1              # account type: 0 = normal cash (STOCK, op 23/24),
                              # 1 = margin/credit (CREDIT, op 33/34 collateral, 27 financed buy).

# derived string for get_trade_detail_data / passorder (JunZhi API wants STOCK/CREDIT).
# Recomputed in init() after JunZhi injects the real ACCOUNT_TYPE param.
_ACCT_TYPE = "CREDIT"


def _param_str(v):
    """Normalize a JunZhi editable parameter to a clean string. JunZhi stores
    a param value VERBATIM including any quote chars the user typed (e.g. the
    field text "127.0.0.1" arrives as the 11-char string '"127.0.0.1"'), and
    numeric-looking text may arrive as int/float. Strip matching surrounding
    quotes + whitespace so values match server-side (access key / account /
    password / accid) regardless of whether the user typed quotes."""
    s = str(v).strip()
    while len(s) >= 2 and s[0] == s[-1] and s[0] in ("\"", "'"):
        s = s[1:-1].strip()
    return s


def _param_bool(v, default=False):
    """Normalize a JunZhi editable parameter (checkBox / text) to a real bool.
    The GUI/checkBox value may arrive as a real bool, or as the string
    'True'/'False' (any case, possibly quoted) / '1'/'0'. Plain `if value` on the
    string 'False' would be truthy -> always normalize before use."""
    if isinstance(v, bool):
        return v
    s = _param_str(v).lower()
    if s in ("true", "1", "yes", "on", "t", "y"):
        return True
    if s in ("false", "0", "no", "off", "f", "n", ""):
        return False
    return default


def _digits(v):
    """Keep only digits from a value (e.g. open-date '2025-11-21'/'20251121' -> '20251121')."""
    try:
        return "".join(ch for ch in str(v) if ch.isdigit())
    except Exception:
        return ""


def _acct_type_str(v):
    """ACCOUNT_TYPE 0/1 (-> STOCK/CREDIT); tolerant of quoted/str input."""
    try:
        return "CREDIT" if int(_param_str(v) or 1) == 1 else "STOCK"
    except Exception:
        return "CREDIT"

# Log output prefers a physical path visible to the native QMT process.
# Override via env QMT_SMC_LOG_DIR if your broker terminal runs in a custom sandbox.
_LOG_ENV_DIR = os.environ.get("QMT_SMC_LOG_DIR", "").strip()
LOG_CANDIDATES = ([os.path.join(_LOG_ENV_DIR, "qmt_smc_client.txt")] if _LOG_ENV_DIR else []) + [
    os.path.join(os.path.expanduser("~"), "qmt_smc_logs", "qmt_smc_client.txt"),
    r"D:\qmt_smc_client.txt",
]
_ACTIVE_LOG = None

# log forwarding to server (LAN remote debugging): _log() also queues a record
# here; _flush_logs() ships the queue to POST /logs on heartbeat / safe points.
_LOG_COMM = None              # set to the active Comm once Driver is built
_LOG_FWD = []                 # pending log records -> server
_LOG_FWD_CAP = 300            # drop oldest beyond this (avoid unbounded growth)

# "All A-share" sector name, \u-escaped to keep this file pure ASCII.
ALL_A_SECTOR = "\u6caa\u6df1A\u80a1"   # All A-share sector name (pure ASCII source via escapes)

# Strategy timing / cadence
HEARTBEAT_SEC = 20            # heartbeat interval (s)
POS_PUSH_SEC = 55            # positions/account push interval (s) ~1/min
MAX_SCAN      = 300           # cap symbols scanned per H1 bar (perf guard)
# When the stock pool is empty, scanning the WHOLE A-share market (300 x 3
# timeframes in a single handlebar) is what makes JunZhi's watchdog auto-kill
# the strategy. The system is pool-driven: no pool -> nothing to trade. Keep
# full-market discovery OFF unless explicitly wanted.
SCAN_FULL_MARKET = False

# Diagnostic symbols: the engine runs a read-only 1D/1H/1M CHoCH/BOS dump and a
# full H1 strategy-signal timeline for these, regardless of pool/authorization.
# Empty -> fall back to the account's current holdings (so signals appear even
# with an empty pool). Edit to e.g. ["601127.SH","000001.SZ"] to force specific.
DIAG_SYMBOLS = []

# Verification trace: set to a symbol (e.g. "601127.SH") to dump that symbol's
# FULL 60m event timeline with REAL dates + scale(internal/swing) + CHoCH/BOS,
# so the operator can match each bar against a chart. "" disables. Read-only.
DIAG_TRACE_SYMBOL = "601127.SH"   # set "" to disable once verified

# JunZhi/QMT hourly K-line period code. QMT stores 1m/5m/15m/30m/60m/1d natively
# -> hourly is "60m", NOT "1h" (requesting "1h" returns near-empty). The user's
# model period is 60-minute. The diag_periods probe confirms availability.
PERIOD_MAIN = "60m"
PERIOD_D1   = "1d"
PERIOD_M15  = "15m"

# Price adjustment (dividend/split) basis for ALL bar fetches. QMT
# get_market_data_ex defaults to dividend_type='follow' (per QMT KB), which means
# prices FOLLOW the chart/model ContextInfo.dividend_type UI setting -- it is
# non-deterministic and, when the chart is on 'back' (post-adjust), cumulative
# dividends/splits inflate historical prices far above the real tradeable price
# (e.g. 300938 showed 95~159 vs a real ~13~49 range) AND ex-rights gaps create
# fake BOS/CHoCH structure and fake -70% "losses". Pin it to 'front' (forward
# adjust): recent prices == real tradeable price, continuous series, no ex-rights
# gaps. Enum: 'none' / 'front' / 'back' / 'front_ratio' / 'back_ratio'.
DIVIDEND_TYPE = "front"

# Trading structure scale. True = SWING (length, the big structure labelled on
# charts) -> fewer, cleaner signals. False = INTERNAL (ilen, small swings) ->
# more signals. User wants the richer set (error-sls.png ~11 signals/stock,
# entries align with INTERNAL BULL_BOS) -> INTERNAL. D1 direction gate stays
# SWING (extract_d1_states hardcodes high_precision=True).
HIGH_PRECISION = False

# Market index gate (Shanghai Composite). Its D1 swing state = bull/bear; it is
# "buyable" only when the latest 60m swing event is a bull CHoCH. A real buy
# requires: stock D1 bull AND market buyable. Latest market status is pinned in
# the signal history.
MARKET_INDEX = "000001.SH"

# Bars fed to the SMC engine per timeframe. Warmup alone eats ~100 bars, so feed
# generously for solid CHoCH/BOS structure context (full local history exists ->
# resampled from 5m, no extra download). Engine replay is O(bars) ~ms per symbol.
MAIN_BARS = 7200   # 60m: ~6.5 years of hourly bars (READ from local cache; deep cache
                   # accumulates over time -- reads never hit the data-permission limit)
D1_BARS   = 1800   # 1d : ~7 years of daily bars (direction context; cache-deep)
M15_BARS  = 400    # 15m: timing-confirm window (recent only; entry confirm)
# Data-download permission window. This account's market-data permission only allows
# ~1 YEAR of history; a download_history_data / get_history_trade_detail_data START
# earlier than this is rejected by JunZhi (the "max start time exceeded" / data-type
# So we CAP every fresh download to this window and rely on the LOCAL CACHE (which
# persists and deepens across sessions) for anything older. READS (md_ex count=N) are
# unaffected -- they return whatever depth the cache holds. Raise if permission grows.
DATA_MAX_BACKDAYS = 360   # a few days inside the 1-year limit (avoid boundary rejects)
HIST_DL_RETRY_SEC = 120   # while 60m history is still short of `need`, re-attempt the
                          # self-download at most this often (s). Makes a fresh machine /
                          # interrupted download self-heal to readiness instead of warming
                          # forever, without spamming download_history_data every scan.
DL_STALL_MAX = 3          # after this many consecutive self-download retries with NO 60m
                          # depth progress (or a failing download API), declare the download
                          # "failed" -> only THEN allow FOLLOW fallback. Self-download is
                          # always tried first; follow is the safety net when it can't work.
# FVG new-high pullback: when a BUY signal fires with its entry price at a NEW HIGH
# (>= the highest high of the prior FVG_NEWHIGH_LOOKBACK bars) AND an unfilled bull FVG
# (fair value gap = demand imbalance) sits BELOW the entry, DON'T chase the high (which is
# where false breakouts trap buyers). Instead rest a BUY limit at the FVG top and wait for
# price to pull back INTO the gap; fill there (discounted, structurally supported entry),
# or abandon if price breaks below the gap. Avoids buying the top of a fake breakout.
# Auto new-stock / convertible-bond subscription (IPO/da-xin). Free to subscribe (pay only if
# allotted, T+2) so we top-up subscribe the MAX allowed for every new issue each trading
# day. Uses the QMT formula API get_ipo_data() (issuePrice/maxPurchaseNum/name/type) + the
# official IPO passorder pattern: passorder(23,1101,acct,code,11,issuePrice,maxNum,...).
# get_new_purchase_limit() (market-cap quota) is logged for visibility; the broker caps an
# over-quota subscription (a rejection is harmless -- subscribing costs nothing).
AUTO_IPO_ENABLED   = False     # default OFF; WEB strategy_param `auto_ipo` turns it on
IPO_SUBSCRIBE_HHMM = "1030"    # submit once/day after this time (safe window 10:30-14:30)
# Shooting-star (long upper shadow) half-sell: near the close (14:50), if a PROFITABLE
# holding's forming DAILY bar is a shooting star -- upper shadow >= SHOOTING_STAR_RATIO x
# the real-body height -- sell HALF the position to lock gains on a likely reversal top.
SHOOTING_STAR_ENABLED = True   # master toggle (strategy_param shooting_star_enabled)
SHOOTING_STAR_RATIO   = 1.5    # upper_shadow >= this * body -> shooting star
SHOOTING_STAR_TIME    = "14:50"  # evaluate the (nearly complete) daily bar at this time
SHOOTING_STAR_FRESH_DAYS = 3   # the half-sell only applies to FRESHLY-built positions (open
                               # within this many calendar days, T+1..) -- it targets a
                               # chase-high entry error, not a long-held winner. A shooting
                               # star on the ENTRY day instead queues a next-day 09:15 sell.
FVG_NEWHIGH_ENABLED  = True    # master toggle (strategy_param fvg_new_high_pullback)
FVG_NEWHIGH_LOOKBACK = 240     # bars back to define "new high" (60m A-share ~4 bars/day
                               # -> ~60 trading days ~ 3-month high; raise for a longer-term
                               # "historical" high via strategy_param fvg_new_high_lookback)
# --- 220: 5-day-high tiered entry + plan-task system ---------------------
# A buy signal whose entry price is a 5-DAY-HIGH breakout is not chased at the
# high; it is layered by FVG availability (daily FVG / 1H FVG / MA50) and the
# remaining tranche waits (as a visible PLAN) for a pullback to the FVG MID
# price or near the 1H MA50. A 52-WEEK-HIGH breakout MUST wait for an FVG; with
# no FVG at all it only emits a signal + an order row marked "needs manual
# confirm" and does NOT submit. Unfilled waits auto-cancel if price makes a new
# high without pulling back. All strategy_param-gated (defaults below).
FIVE_DAY_HIGH_ENABLED = True   # master toggle (strategy_param five_day_high_tiered)
FIVE_DAY_LOOKBACK     = 5      # prior DAILY bars that define a "5-day high"
WEEK52_LOOKBACK       = 250    # prior DAILY bars ~ 52 weeks -> "52-week high"
FVG_MID_ENTRY         = True   # pullback target = FVG MID (top+btm)/2, not the top
MA50_NEAR_PCT         = 0.01   # no-FVG case: buy remainder when px <= MA50*(1+this)
TIER_HFVG_NOW         = 1.0 / 3.0   # 1H-FVG case: immediate tranche fraction (rest waits)
TIER_MA50_NOW         = 0.5         # no-FVG case: immediate tranche fraction (rest waits)
# --- 222: structural exit close-confirmation -----------------------------
# Price-action / structure EXITS (bear CHoCH / BOS reversal) fire on the still-FORMING
# live bar and can be a FALSE breakout that recovers by the bar close. These reasons must
# be CONFIRMED by the bar CLOSING (see _confirm_struct_exits) before selling. Price/level
# stops (sl_hit / atr_stop / tp_hit / ma_stop / trend_line_stop / *_takeover_stop) are NOT
# structural and act immediately (a stop is a to-price trigger).
STRUCT_EXIT_REASONS = ("rev_choch", "rev_bos", "ict_bear_exit", "swing_exit")
STRUCT_EXIT_CONFIRM = True          # master toggle (strategy_param struct_exit_confirm)
# Daily-T strategy (5-minute) = RSI overbought-pullback exit + MA20-pullback re-entry
# (replaces the MA-crossover rule, which still had a low win rate). One round/day:
#   SELL    : 5m RSI rises above DAYT_RSI_OB, then falls back >= DAYT_RSI_PULLBACK
#             points from its running peak (e.g. peak 75 -> sell at 73).
#   BUY BACK: price pulls back to ~MA20 (preferred, deepest = cheapest). Guaranteed
#             buy-back: if price re-enters the MA10..MA20 band but bounces back out
#             upward before reaching MA20, buy there; and if still unfilled at the
#             close cutoff, buy at the close. A main-strategy SELL on the stock during
#             the wait CANCELS the buy-back (the position is being exited anyway).
DAYT_PERIOD       = "5m"
DAYT_RSI_PERIOD   = 14
DAYT_RSI_OB       = 75.0   # RSI overbought threshold
DAYT_RSI_PULLBACK = 2.0    # sell once RSI falls this many points from its peak (>OB)
DAYT_MA_FAST      = 10      # MA10 -> upper edge of the buy-back band
DAYT_MA_SLOW      = 20      # MA20 -> preferred buy-back target
# Upside stop = a tiered loss cap expressed as a single best-fit % of the sell price,
# clamped to [MIN, MAX] yuan. 0.1% is the least-squares fit to the operator's tiered
# caps (<10y -> 0.05, 10-100y -> 0.10, >100y -> 0.20) and never breaches them; the clamp
# keeps cheap stocks at a usable ~0.05 floor and pricey stocks at a 0.20 ceiling.
DAYT_STOP_PCT     = 0.001   # 0.1% of the sell price
DAYT_STOP_MIN     = 0.05    # floor   (cheap stocks): loss cap >= 0.05 yuan
DAYT_STOP_MAX     = 0.20    # ceiling (pricey stocks): loss cap <= 0.20 yuan
DAYT_EOD_HHMM     = "1456"  # local HHMM cutoff: settle any open T at close, no new T
DAYT_PERIOD_EXEC  = "1m"    # buy-back execution granularity: the SELL stays a 5m RSI
                            #   signal, but the buy-back leg is resolved on 1m bars so a
                            #   stop-vs-MA20 touch inside the same 5m bar is time-ordered.
DAYT_SIM_BARS     = 13000   # ~1 trading year of 5m bars for the on-demand history backtest
DAYT_SIM_BARS_1M  = 64000   # ~1 trading year of 1m bars (execution layer); if QMT caps the
                            #   count, days lacking 1m fall back to 5m intra-bar execution.

# ---- Daily-T RULE selector -----------------------------------------------------
# "momentum" (default, user 2026-07-04) = SELL-FIRST-only intraday-T on 1-minute bars.
# (2026-07-04 REVERTED the pullback-sell / rebound-buy variant back to spike-sell /
#  touch-buy so the operator can isolate whether the tiered stop OR the fade logic moved
#  the win-rate. May re-enable the fade/rebound + change the stop to 1.0 yuan later.)
#   SELL  : a 3-bar rise >= DAYT_UP_TRIG% and NOT at limit-up -> SELL @ that bar's close.
#   BUY BACK (OCO, first TOUCH wins):
#     - PROFIT: price falls DAYT_UP_RETRACE% below the sell price -> buy back lower.
#     - STOP  : price rises a TIERED yuan cap above the sell price -> buy back (mai-fei
#               guard). Cap = DAYT_STOP_LO_YUAN if sell<DAYT_STOP_SPLIT else DAYT_STOP_HI_YUAN.
#     Same-bar both touched -> STOP (conservative). Else guaranteed buy at the close.
#   One round/day. "3 bars" = DAYT_MOM_WIN one-minute bars. Always sell-first, so the
#   server record pairing (sell-opens / buy-closes) computes spread/win.
# "rsi" = the previous 5m RSI/MA rule (kept for one-flip reversibility).
DAYT_RULE         = "momentum"
DAYT_MOM_WIN      = 3        # rolling window = 3 one-minute bars (~3 minutes) for the spike test
DAYT_UP_TRIG      = 3.0      # spike: 3-min rise >= 3% -> T-sell
DAYT_UP_RETRACE   = 1.0      # profit buy-back: price falls this % below the sell price
DAYT_STOP_SPLIT   = 100.0    # tiered stop split: sell price < 100 yuan vs >= 100 yuan
DAYT_STOP_LO_YUAN = 0.5      # stop cap for sell price < 100 yuan
DAYT_STOP_HI_YUAN = 0.5      # stop cap for sell price >= 100 yuan (2026-07-04: unified to 0.5 for A/B test)
DAYT_LIMIT_GUARD  = 0.005    # skip if within 0.5% of the limit-up price (treated as board-locked)
# ---- DIP-T (opposite direction: buy the dip, sell the rebound; 2026-07-08) --------
# 3-bar drop >= DAYT_DN_TRIG% and NOT at limit-down and NOT below the recent structure
# low -> BUY; sell after price rebounds DAYT_DN_REBOUND% above the buy (no stop; EOD
# settle). Emitted normalised sell-first (like the high-T) so the server record pairing
# works; the action carries a '_dip' suffix so high-T and dip-T are separable/mergeable.
DAYT_DIP_ENABLED  = True     # master toggle for the dip-T direction
DAYT_DN_TRIG      = 5.0      # dip: 3-bar drop >= 5% -> T-buy
DAYT_DN_REBOUND   = 1.0      # dip sell: price rebounds this % above the buy price
DAYT_STRUCT_LOOK  = 30       # structure-low window (1m bars): don't buy a break of the prior low

# ---- pre-market / trading-session schedule (A-share local wall-clock) ----------
# Signals are only executed inside a real trading session; entries produced AFTER the
# close defer to the next day's CALL AUCTION (09:15-09:25), which forbids cancels so
# they go in as plain LIMIT orders capped at AUCTION_PREMIUM (multi-confluence orders
# bypass the cap -> AUCTION_CONFLUENCE_PREMIUM). 14:55 is treated as the day's close:
# a forced final scan uses the running 60m bar so the day's last buy still fires before
# the real 15:00 close. All boundaries are cfg.p()-overridable (defaults below).
PREMARKET_ENABLED   = True     # master toggle (strategy_param premarket_enabled)
SESSION_GUARD       = True     # gate live orders to valid trading sessions
SESS_AUCTION_OPEN   = "09:15"  # call-auction opens (orders accepted)
SESS_AUCTION_END    = "09:25"  # call-auction matched
SESS_CONT_OPEN      = "09:30"  # continuous trading opens
SESS_AM_END         = "11:30"
SESS_PM_OPEN        = "13:00"
SESS_FINAL_MAIN     = "14:54"  # 224: MAIN-BOARD day's-last signal fires here (running 60m bar
                               # as close proxy) and is submitted ~14:55 during CONTINUOUS
                               # trading -- 15:00 is the close (market-close) so a main-board close order
                               # must go in BEFORE it. Afterhours boards (688/300) instead wait
                               # for the real 15:00 close -> 15:05 fixed-price.
SESS_FINAL_SCAN     = "15:00"  # 60m bar CLOSES at 15:00 -> AFTERHOURS(688/300) day's last
                               # signals fire here (real closed bar) and route to the 15:05
                               # after-hours fixed-price session. Main-board is handled earlier
                               # at SESS_FINAL_MAIN; only residual main-board stop-loss sells
                               # (not tradeable at close) defer to next-day 09:15.
SESS_CLOSE          = "15:00"  # real close (kept for compatibility / phase math)
SESS_AFTERHOURS     = "15:05"  # after-hours fixed-price session opens (STAR/ChiNext; orders
                               # submitted at the day's CLOSE price, prType 49 pan-hou ding-jia)
SESS_AFTERHOURS_END = "15:30"  # after-hours fixed-price session closes
AFTERHOURS_ENABLED  = True     # master toggle (strategy_param afterhours_enabled)
AUCTION_PREMIUM     = 2.0      # max % premium for an auction limit buy (non-confluence)
AUCTION_CONF_PREMIUM= 9.5      # confluence buys bypass the 2% cap (bounded by limit-up)
AUCTION_REVALIDATE  = True     # re-confirm the buy signal before placing the auction order
DEFERRED_STATE_FILE = "junzhi_deferred.json"   # next-auction queue persistence (next to log)
OWNED_STATE_FILE = "junzhi_owned.json"         # strategy-owned rounds persistence (next to log)
PLANS_STATE_FILE = "junzhi_plans.json"         # 220 plan-task queue persistence (next to log)
PROTECTIONS_STATE_FILE = "junzhi_protections.json"  # dynamic protection locks (stoploss/drawdown)
INSTANCE_FILE = "junzhi_instance.json"         # 226 newest-init token file: every init() claims
                                               # trading ownership by writing its id here; an older
                                               # instance still running (JunZhi param-toggle/reload
                                               # zombie with a STALE LIVE_TRADING snapshot) sees a
                                               # different id and refuses to place ANY real order.
INSTANCE_CHECK_SEC = 5                         # min seconds between instance-file re-reads

# ---- weight-driven swap (low-weight/low-profit rotation): when a HIGHER-weight pool candidate has a buy
# signal but cannot be funded (no cash), free room by selling the LOWEST-weight +
# LOWEST-profit non-keep holding, then buy the candidate once the sell frees cash.
# Tightly bounded to avoid churn / dumping winners; all under the 3 live locks.
WEIGHT_SWAP_ENABLED   = True   # master toggle (strategy_param weight_swap_enabled)
WEIGHT_SWAP_MIN_GAP   = 2      # candidate.weight - victim.weight must be >= this
WEIGHT_SWAP_PROFIT_CEIL = 5.0  # only evict holdings whose P&L% <= this (low profit; protect winners)
WEIGHT_SWAP_MAX_AGE   = 7200   # seconds a pending swap-in buy waits for cash before expiring

API_PREFIX = "/api/v1/client"
HMAC_INFO  = b"xbyfund-hmac-v1"


# =====================================================================
# 1. LOGGING  (multi-path fallback + boot marker; prints to junzhi panel)
# =====================================================================
def _candidate_paths():
    paths = list(LOG_CANDIDATES)
    try:
        paths.append(os.path.join(os.getcwd(), "junzhi_client.txt"))
    except Exception:
        pass
    return paths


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
            print("XBY LOGWRITE FAIL %s : %r" % (path, e))
        except Exception:
            pass
        return False


def _log(title, obj=""):
    global _ACTIVE_LOG, _LOG_FWD
    line = "\n===== %s =====\n%s\n" % (title, str(obj)[:3000])
    try:
        print(line)
    except Exception:
        pass
    # queue for server forwarding (shipped by _flush_logs on heartbeat)
    try:
        _LOG_FWD.append({"level": "info", "tag": "client",
                         "message": ("%s: %s" % (title, obj))[:800],
                         "ts": int(time.time() * 1000)})
        if len(_LOG_FWD) > _LOG_FWD_CAP:
            del _LOG_FWD[:len(_LOG_FWD) - _LOG_FWD_CAP]
    except Exception:
        pass
    if _ACTIVE_LOG is not None:
        if _try_write(_ACTIVE_LOG, line, "a"):
            return
        _ACTIVE_LOG = None
    for p in _candidate_paths():
        if _try_write(p, line, "a"):
            _ACTIVE_LOG = p
            return


def _flush_logs():
    """Ship queued _log records to the server (POST /logs). No-op until the
    Comm is registered. Never raises; uses signed post (re-registers on 401).
    Note: post() must NOT call _log on failure or this would recurse."""
    global _LOG_FWD
    if _LOG_COMM is None or not _LOG_COMM.client_id or not _LOG_FWD:
        return
    batch = _LOG_FWD[:50]
    try:
        if _LOG_COMM.post("/logs", {"logs": batch}) is not None:
            _LOG_FWD = _LOG_FWD[len(batch):]
    except Exception:
        pass


def _log_reset():
    global _ACTIVE_LOG
    header = "XBYFUND-A client log  %s\n" % time.strftime("%Y-%m-%d %H:%M:%S")
    for p in _candidate_paths():
        if _try_write(p, header, "w"):
            _ACTIVE_LOG = p
            try:
                print("XBY LOG -> %s ; cwd=%s" % (p, os.getcwd()))
            except Exception:
                pass
            return
    try:
        print("XBY LOG: NO writable path; cwd=%s candidates=%s"
              % (os.getcwd(), _candidate_paths()))
    except Exception:
        pass


# BOOT marker: runs at module import (even a compile/load-only run). If this
# appears but no "probe start (init)" follows, junzhi loaded the file but did
# NOT call init() -> run it as a backtest/model-trade on a stock with H1 period.
def _boot_marker():
    for p in _candidate_paths():
        if _try_write(p, "\n[BOOT] module loaded %s cwd=%s\n"
                      % (time.strftime("%Y-%m-%d %H:%M:%S"), _safe_cwd()), "a"):
            try:
                print("XBY BOOT marker -> %s" % p)
            except Exception:
                pass
            return


def _safe_cwd():
    try:
        return os.getcwd()
    except Exception:
        return "?"


def _mark(tag):
    """Diagnostic breadcrumb: print to JunZhi output window AND append to the log
    file. Used to pinpoint exactly how far execution gets (module load vs init)."""
    line = "[%s] %s cwd=%s" % (tag, time.strftime("%Y-%m-%d %H:%M:%S"), _safe_cwd())
    try:
        print("XBY %s" % line)
    except Exception:
        pass
    for p in _candidate_paths():
        if _try_write(p, "\n" + line + "\n", "a"):
            return


# NOTE: no module-level executable statements below this point. QMT's LIVE
# (model-trade) formula loader appears to reject/destruct a python formula whose
# module body runs bare calls at import time (backtest tolerates it, live does
# not -> init() was never called). All breadcrumbs now fire from INSIDE init().
# _boot_marker() used to be called here; moved into init() as _mark("INIT ENTERED").


# =====================================================================
# 2. CRYPTO + COMM  (HKDF-SHA256 -> HMAC-SHA256 signature, raw socket)
# =====================================================================
def hkdf_sha256(ikm, salt, info, length):
    # HKDF-Extract then Expand (RFC 5869). Matches C# HKDF.DeriveKey.
    prk = hmac.new(salt, ikm, hashlib.sha256).digest()
    okm = b""
    t = b""
    i = 1
    while len(okm) < length:
        t = hmac.new(prk, t + info + bytes([i]), hashlib.sha256).digest()
        okm += t
        i += 1
    return okm[:length]


def _sha256_b64(body_bytes):
    return base64.b64encode(hashlib.sha256(body_bytes).digest()).decode("ascii")


def _rand_nonce():
    try:
        return base64.b16encode(os.urandom(16)).decode("ascii").lower()
    except Exception:
        return "%d" % int(time.time() * 1000000)


def _dechunk(data):
    """Decode HTTP/1.1 chunked transfer-encoding body -> raw bytes."""
    out = []
    i = 0
    n = len(data)
    while i < n:
        j = data.find(b"\r\n", i)
        if j < 0:
            break
        size_str = data[i:j].split(b";")[0].strip()
        try:
            size = int(size_str, 16)
        except Exception:
            break
        if size == 0:
            break
        start = j + 2
        out.append(data[start:start + size])
        i = start + size + 2
    return b"".join(out)


MAX_HTTP_RESP_BYTES = 8 * 1024 * 1024  # 8 MiB cap against malformed/oversized responses


def _http_request(host, port, method, path, headers, body, timeout):
    """Minimal HTTP/1.1 over raw socket (plain http only, no TLS).

    Avoids urllib so the JunZhi backtest import-whitelist only needs
    'socket'. For non-loopback links, route via WireGuard/Tailscale or a
    local TLS tunnel sidecar (see deploy/tls-tunnel.md).
    Returns (status_code, body_bytes); raises on socket error or >8 MiB reply.
    """
    if body is None:
        body = b""
    lines = ["%s %s HTTP/1.1" % (method, path), "Host: %s:%d" % (host, port),
             "Connection: close"]
    has_len = False
    for k in headers:
        if k.lower() == "content-length":
            has_len = True
        lines.append("%s: %s" % (k, headers[k]))
    if method == "POST" and not has_len:
        lines.append("Content-Length: %d" % len(body))
    head = ("\r\n".join(lines) + "\r\n\r\n").encode("ascii")
    s = socket.create_connection((host, port), timeout=timeout)
    try:
        s.settimeout(timeout)
        s.sendall(head)
        if body:
            s.sendall(body)
        chunks = []
        total = 0
        while True:
            buf = s.recv(8192)
            if not buf:
                break
            total += len(buf)
            if total > MAX_HTTP_RESP_BYTES:
                raise ValueError("http_response_exceeds_limit")
            chunks.append(buf)
        raw = b"".join(chunks)
    finally:
        try:
            s.close()
        except Exception:
            pass
    sep = raw.find(b"\r\n\r\n")
    if sep < 0:
        return -1, raw
    header_blob = raw[:sep].decode("latin-1", "ignore")
    body_bytes = raw[sep + 4:]
    status_line = header_blob.split("\r\n", 1)[0]
    parts = status_line.split(" ")
    code = -1
    if len(parts) >= 2 and parts[1].isdigit():
        code = int(parts[1])
    hl = header_blob.lower()
    if ("transfer-encoding:" in hl) and ("chunked" in hl):
        body_bytes = _dechunk(body_bytes)
    return code, body_bytes


class Comm:
    """REST client: access-key + HKDF-derived HMAC signature + retry."""

    def __init__(self, server_ip, server_port, account, trading_pwd, access_key):
        # IP/domain (string) + port (integer) configured separately; build the
        # http:// base here (plain http only -> JunZhi whitelist needs no urllib).
        # Robust: tolerate a full URL pasted into SERVER_IP (http://ip:port/path)
        # -> extract a CLEAN host (no scheme/port/path), else getaddrinfo fails.
        h = str(server_ip).strip().strip('"').strip("'").strip()   # drop stray quotes/space
        if "://" in h:
            h = h.split("://", 1)[1]
        h = h.split("/", 1)[0]                 # drop any path
        emb_port = None
        if ":" in h:                           # a :port accidentally in the IP field
            h, _p = h.split(":", 1)
            try:
                emb_port = int(_p)
            except Exception:
                emb_port = None
        # keep only valid host chars (IPv4/domain): strips hidden/invalid chars
        h = "".join(ch for ch in h if ch.isalnum() or ch in ".-_")
        self.host = h
        try:
            self.port = int(server_port)
        except Exception:
            self.port = emb_port or 80
        self.base = "http://%s:%d%s" % (self.host, self.port, API_PREFIX)
        self.account = account
        self.trading_pwd = str(trading_pwd or "")
        self.access_key = access_key
        self.client_id = ""
        self.hmac_key = hkdf_sha256(
            self.trading_pwd.encode("utf-8"), account.encode("utf-8"), HMAC_INFO, 32)
        self.buffer = []          # offline buffer: list of (ep, obj)
        self.last_error = ""
        self.last_rtt_ms = 0      # measured round-trip of last request
        self._fail_streak = 0     # consecutive flush failures for exponential backoff
        self._backoff_until = 0.0 # unix seconds until next flush attempt

    # -- low level --------------------------------------------------
    def _request(self, ep, obj, signed=True):
        # raw-socket HTTP only (no urllib) -> JunZhi whitelist needs just
        # 'socket' + 'math'. Plain http to 127.0.0.1 / remote IP:port.
        path = API_PREFIX + ep
        body = json.dumps(obj, ensure_ascii=True).encode("utf-8") if obj is not None else b""
        method = "POST" if obj is not None else "GET"
        headers = {"Content-Type": "application/json", "X-Access-Key": self.access_key}
        if signed:
            ts = str(int(time.time() * 1000))
            nonce = _rand_nonce()
            body_hash = _sha256_b64(body)
            canonical = "%s\n%s\n%s\n%s\n%s" % (method, path, ts, nonce, body_hash)
            sig = base64.b64encode(
                hmac.new(self.hmac_key, canonical.encode("utf-8"), hashlib.sha256).digest()
            ).decode("ascii")
            headers["X-Client-Id"] = self.client_id
            headers["X-Timestamp"] = ts
            headers["X-Nonce"] = nonce
            headers["X-Signature"] = sig
        try:
            _t0 = time.time()
            code, raw = _http_request(self.host, self.port, method, path, headers,
                                      (body if method == "POST" else None), 8)
            self.last_rtt_ms = int((time.time() - _t0) * 1000)
            text = raw.decode("utf-8", "ignore")
            try:
                return code, (json.loads(text) if text else {})
            except Exception:
                return code, {"raw": text}
        except Exception as e:
            self.last_error = repr(e)
            return -1, {"error": repr(e)}

    # -- envelope helpers ------------------------------------------
    def register(self, client_type="autonomous", client_version=VERSION,
                 host_info="", caps=None):
        obj = {"account": self.account, "trading_password": self.trading_pwd,
               "client_type": client_type, "client_version": client_version,
               "host_info": host_info, "capabilities": caps or ["scan", "trade", "report"]}
        code, env = self._request("/register", obj, signed=False)
        if code == 200 and env.get("ok"):
            data = env.get("data") or {}
            self.client_id = data.get("client_id", "")
            return data
        self.last_error = "register code=%s env=%s" % (code, env)
        return None

    def post(self, ep, obj):
        """signed POST; on auth loss (401) try one re-register then retry."""
        code, env = self._request(ep, obj, signed=True)
        if code == 401:
            if self.register():
                code, env = self._request(ep, obj, signed=True)
        if code == 200 and env.get("ok"):
            return env.get("data")
        self.last_error = "%s code=%s env=%s" % (ep, code, env)
        return None

    def get(self, ep):
        code, env = self._request(ep, None, signed=True)
        if code == 401:
            if self.register():
                code, env = self._request(ep, None, signed=True)
        if code == 200 and env.get("ok"):
            return env.get("data")
        self.last_error = "%s code=%s env=%s" % (ep, code, env)
        return None

    # offline buffering: queue a report; flush opportunistically without freezing handlebar()
    def buffered_post(self, ep, obj):
        self.buffer.append((ep, obj))
        if len(self.buffer) > 200:
            self.buffer = self.buffer[-200:]
        self.flush(max_items=5, max_sec=1.5)

    def flush(self, max_items=5, max_sec=1.5, now_fn=None):
        """Drain up to `max_items` within `max_sec`. Immediately breaks on first
        failed POST and applies exponential backoff (15s->30s->60s->120s) so an
        unreachable server can NEVER block stop-loss execution in handlebar()."""
        if not self.buffer:
            return 0
        clock = now_fn or time.time
        now = clock()
        if now < self._backoff_until:
            return 0
        sent = 0
        idx = 0
        total = len(self.buffer)
        while idx < total and sent < max_items:
            if sent > 0 and (clock() - now) >= max_sec:
                break
            ep, obj = self.buffer[idx]
            if self.post(ep, obj) is None:
                self._fail_streak = min(self._fail_streak + 1, 6)
                delay = min(15.0 * (2 ** (self._fail_streak - 1)), 120.0)
                self._backoff_until = clock() + delay
                break
            self._fail_streak = 0
            self._backoff_until = 0.0
            sent += 1
            idx += 1
        if idx > 0:
            self.buffer = self.buffer[idx:]
        if len(self.buffer) > 200:
            self.buffer = self.buffer[-200:]
        return sent


# =====================================================================
# 3. INDICATORS  (pure python, no numpy)
# =====================================================================
_INF = float("inf")


def ema(values, period):
    n = len(values)
    if n == 0:
        return []
    alpha = 2.0 / (period + 1.0)
    out = [0.0] * n
    out[0] = float(values[0])
    for i in range(1, n):
        out[i] = alpha * float(values[i]) + (1.0 - alpha) * out[i - 1]
    return out


def ema_bull(closes, fast, mid, slow):
    if len(closes) < slow + 1:
        return False
    f = ema(closes, fast)[-1]
    m = ema(closes, mid)[-1]
    s = ema(closes, slow)[-1]
    return f > m > s


def ema_bull_rising(closes, fast, mid):
    if len(closes) < mid + 2:
        return False
    f = ema(closes, fast)
    m = ema(closes, mid)
    return f[-1] > m[-1] and f[-1] > f[-2]


def atr(highs, lows, closes, period):
    n = len(closes)
    if n < period + 1:
        return 0.0
    trs = []
    for i in range(1, n):
        tr = max(highs[i] - lows[i],
                 abs(highs[i] - closes[i - 1]),
                 abs(lows[i] - closes[i - 1]))
        trs.append(tr)
    # Wilder smoothing
    a = sum(trs[:period]) / period
    for i in range(period, len(trs)):
        a = (a * (period - 1) + trs[i]) / period
    return a


def line_val(x1, p1, x2, p2, x):
    if x2 == x1:
        return p2
    slope = (p2 - p1) / (x2 - x1)
    return p1 + slope * (x - x1)


# =====================================================================
# 4. SMC ENGINE  (ported from xbysmc/core/engine.py, pure python)
#    time is fed as an integer bar index (monotonic) -> robust, no
#    timestamp parsing. real bar time tracked separately for reports.
# =====================================================================
EV_NONE = 0
EV_BULL_CHOCH = 1
EV_BEAR_CHOCH = 2
EV_BULL_BOS = 3
EV_BEAR_BOS = 4
SCALE_INTERNAL = 0
SCALE_SWING = 1

_EV_NAME = {EV_BULL_CHOCH: "BULL_CHoCH", EV_BEAR_CHOCH: "BEAR_CHoCH",
            EV_BULL_BOS: "BULL_BOS", EV_BEAR_BOS: "BEAR_BOS"}
_SCALE_NAME = {SCALE_INTERNAL: "internal", SCALE_SWING: "swing"}


class Ev:
    __slots__ = ("scale", "kind", "level", "rmin", "rmax", "t", "origin")

    def __init__(self, scale, kind, level, rmin, rmax, t, origin):
        self.scale = scale; self.kind = kind; self.level = level
        self.rmin = rmin; self.rmax = rmax; self.t = t; self.origin = origin

    def is_bull(self):
        return self.kind in (EV_BULL_CHOCH, EV_BULL_BOS)

    def is_choch(self):
        return self.kind in (EV_BULL_CHOCH, EV_BEAR_CHOCH)


class SMCEngine:
    def __init__(self, length=50, internal_length=5, high_precision=False,
                 filter_conf=False):
        self.length = length
        self.ilen = internal_length
        self.high_precision = high_precision
        self.filter_conf = filter_conf
        self.cap = length * 40 + 200
        self.warming = True

        self.at_open = []; self.at_high = []; self.at_low = []
        self.at_close = []; self.at_time = []; self.at_vol = []

        self.trend = 0
        self.top_y = 0.0; self.btm_y = 0.0
        self.top_t = None; self.btm_t = None
        self.top_cross = True; self.btm_cross = True
        self.os_swing = 0
        self.since_top_min = _INF; self.since_btm_max = -_INF
        self.trail_up = 0.0; self.trail_dn = 0.0

        self.itrend = 0
        self.itop_y = 0.0; self.ibtm_y = 0.0
        self.itop_t = None; self.ibtm_t = None
        self.itop_cross = True; self.ibtm_cross = True
        self.os_int = 0
        self.isince_top_min = _INF; self.isince_btm_max = -_INF

        self.swh_y = [0.0, 0.0]; self.swh_t = [None, None]; self.swh_n = 0
        self.swl_y = [0.0, 0.0]; self.swl_t = [None, None]; self.swl_n = 0

        self.sw_choch_dir = 0
        self.sw_choch_level = 0.0; self.sw_choch_rmin = 0.0
        self.sw_choch_rmax = 0.0; self.sw_choch_time = None
        self.int_choch_dir = 0
        self.int_choch_level = 0.0; self.int_choch_rmin = 0.0
        self.int_choch_rmax = 0.0; self.int_choch_time = None

        self._trade_events = []
        self._swing_events = []     # SWING-scale events of the last bar (both scales tracked)

    def _hir(self, frm, to):
        return max(self.at_high[frm:to + 1])

    def _lor(self, frm, to):
        return min(self.at_low[frm:to + 1])

    def _idx(self, t):
        n = len(self.at_time)
        if n == 0:
            return 0
        if t <= self.at_time[0]:
            return 0
        if t >= self.at_time[-1]:
            return n - 1
        # at_time is monotonic ints -> binary search
        lo, hi = 0, n - 1
        while lo < hi:
            mid = (lo + hi + 1) // 2
            if self.at_time[mid] <= t:
                lo = mid
            else:
                hi = mid - 1
        return lo

    def _append(self, o, h, l, c, t):
        self.at_open.append(o); self.at_high.append(h); self.at_low.append(l)
        self.at_close.append(c); self.at_time.append(t)
        if len(self.at_close) > self.cap:
            rem = len(self.at_close) - self.cap
            del self.at_open[:rem]; del self.at_high[:rem]; del self.at_low[:rem]
            del self.at_close[:rem]; del self.at_time[:rem]

    def _emit(self, scale, kind, level, rmin, rmax, t, origin):
        if scale == SCALE_SWING:
            if kind == EV_BULL_CHOCH:
                self.sw_choch_dir = 1; self.sw_choch_level = level
                self.sw_choch_rmin = rmin; self.sw_choch_rmax = rmax; self.sw_choch_time = t
            elif kind == EV_BEAR_CHOCH:
                self.sw_choch_dir = -1; self.sw_choch_level = level
                self.sw_choch_rmin = rmin; self.sw_choch_rmax = rmax; self.sw_choch_time = t
        else:
            if kind == EV_BULL_CHOCH:
                self.int_choch_dir = 1; self.int_choch_level = level
                self.int_choch_rmin = rmin; self.int_choch_rmax = rmax; self.int_choch_time = t
            elif kind == EV_BEAR_CHOCH:
                self.int_choch_dir = -1; self.int_choch_level = level
                self.int_choch_rmin = rmin; self.int_choch_rmax = rmax; self.int_choch_time = t
        if self.warming:
            return
        ev = Ev(scale, kind, level, rmin, rmax, t, origin)
        if scale == SCALE_SWING:
            self._swing_events.append(ev)        # collect swing events regardless of trade scale
        trade_scale = (scale == SCALE_SWING) if self.high_precision else (scale == SCALE_INTERNAL)
        if not trade_scale:
            return
        self._trade_events.append(ev)

    def _process_last(self):
        b = len(self.at_close) - 1
        if b < max(self.length, self.ilen) + 1:
            return
        pv_top = self.top_y; pv_btm = self.btm_y
        pv_itop = self.itop_y; pv_ibtm = self.ibtm_y
        ah = self.at_high; al = self.at_low; ac = self.at_close; at = self.at_time

        upperS = self._hir(b - self.length + 1, b)
        lowerS = self._lor(b - self.length + 1, b)
        prevS = self.os_swing
        if ah[b - self.length] > upperS:
            self.os_swing = 0
        elif al[b - self.length] < lowerS:
            self.os_swing = 1
        top_v = ah[b - self.length] if (self.os_swing == 0 and prevS != 0) else 0.0
        btm_v = al[b - self.length] if (self.os_swing == 1 and prevS != 1) else 0.0

        upperI = self._hir(b - self.ilen + 1, b)
        lowerI = self._lor(b - self.ilen + 1, b)
        prevI = self.os_int
        if ah[b - self.ilen] > upperI:
            self.os_int = 0
        elif al[b - self.ilen] < lowerI:
            self.os_int = 1
        itop_v = ah[b - self.ilen] if (self.os_int == 0 and prevI != 0) else 0.0
        ibtm_v = al[b - self.ilen] if (self.os_int == 1 and prevI != 1) else 0.0

        if top_v != 0:
            self.top_cross = True; self.top_y = top_v; self.top_t = at[b - self.length]
            self.trail_up = top_v; self.since_top_min = self._lor(b - self.length, b)
            self.swh_y[1] = self.swh_y[0]; self.swh_t[1] = self.swh_t[0]
            self.swh_y[0] = top_v; self.swh_t[0] = at[b - self.length]
            if self.swh_n < 2:
                self.swh_n += 1
        if btm_v != 0:
            self.btm_cross = True; self.btm_y = btm_v; self.btm_t = at[b - self.length]
            self.trail_dn = btm_v; self.since_btm_max = self._hir(b - self.length, b)
            self.swl_y[1] = self.swl_y[0]; self.swl_t[1] = self.swl_t[0]
            self.swl_y[0] = btm_v; self.swl_t[0] = at[b - self.length]
            if self.swl_n < 2:
                self.swl_n += 1
        if itop_v != 0:
            self.itop_cross = True; self.itop_y = itop_v; self.itop_t = at[b - self.ilen]
            self.isince_top_min = self._lor(b - self.ilen, b)
        if ibtm_v != 0:
            self.ibtm_cross = True; self.ibtm_y = ibtm_v; self.ibtm_t = at[b - self.ilen]
            self.isince_btm_max = self._hir(b - self.ilen, b)

        if al[b] < self.since_top_min: self.since_top_min = al[b]
        if ah[b] > self.since_btm_max: self.since_btm_max = ah[b]
        if ah[b] > self.trail_up: self.trail_up = ah[b]
        if al[b] < self.trail_dn: self.trail_dn = al[b]
        if al[b] < self.isince_top_min: self.isince_top_min = al[b]
        if ah[b] > self.isince_btm_max: self.isince_btm_max = ah[b]

        # confluence filter (K-line body shape; only gates the internal scale)
        ao = self.at_open
        bull_conc = bear_conc = True
        if self.filter_conf:
            upbody = ah[b] - max(ac[b], ao[b])
            dnbody = min(ac[b], ao[b]) - al[b]
            bull_conc = upbody > dnbody
            bear_conc = upbody < dnbody

        # internal bull
        if (ac[b] > self.itop_y and ac[b - 1] <= pv_itop and self.itop_cross
                and self.top_y != self.itop_y and bull_conc):
            choch = self.itrend < 0
            rmax = self._hir(self._idx(self.itop_t), b)
            self._emit(SCALE_INTERNAL, EV_BULL_CHOCH if choch else EV_BULL_BOS,
                       self.itop_y, self.isince_top_min, rmax, at[b], self.itop_t)
            self.itop_cross = False; self.itrend = 1
        # swing bull
        if ac[b] > self.top_y and ac[b - 1] <= pv_top and self.top_cross:
            choch = self.trend < 0
            rmax = self._hir(self._idx(self.top_t), b)
            self._emit(SCALE_SWING, EV_BULL_CHOCH if choch else EV_BULL_BOS,
                       self.top_y, self.since_top_min, rmax, at[b], self.top_t)
            self.top_cross = False; self.trend = 1
        # internal bear
        if (ac[b] < self.ibtm_y and ac[b - 1] >= pv_ibtm and self.ibtm_cross
                and self.btm_y != self.ibtm_y and bear_conc):
            choch = self.itrend > 0
            rmin = self._lor(self._idx(self.ibtm_t), b)
            self._emit(SCALE_INTERNAL, EV_BEAR_CHOCH if choch else EV_BEAR_BOS,
                       self.ibtm_y, rmin, self.isince_btm_max, at[b], self.ibtm_t)
            self.ibtm_cross = False; self.itrend = -1
        # swing bear
        if ac[b] < self.btm_y and ac[b - 1] >= pv_btm and self.btm_cross:
            choch = self.trend > 0
            rmin = self._lor(self._idx(self.btm_t), b)
            self._emit(SCALE_SWING, EV_BEAR_CHOCH if choch else EV_BEAR_BOS,
                       self.btm_y, rmin, self.since_btm_max, at[b], self.btm_t)
            self.btm_cross = False; self.trend = -1

    def update(self, o, h, l, c, t):
        self._trade_events = []
        self._swing_events = []
        self._append(o, h, l, c, t)
        self._process_last()
        return self._trade_events

    def warmup_bar(self, o, h, l, c, t):
        """Warmup feed: build structure state but emit no trade events."""
        self._append(o, h, l, c, t)
        self._process_last()

    def finish_warmup(self):
        self.warming = False

    def swing_high_pts(self):
        if self.swh_n >= 2:
            return (self.swh_t[1], self.swh_y[1], self.swh_t[0], self.swh_y[0])
        return None

    def swing_low_pts(self):
        if self.swl_n >= 2:
            return (self.swl_t[1], self.swl_y[1], self.swl_t[0], self.swl_y[0])
        return None


# =====================================================================
# 4b. ICT ENGINE  (independent port of ICT.pine = LuxAlgo ICT Concepts).
#     A SEPARATE computation alongside SMCEngine -- it does NOT touch or
#     reuse any SMC state. Drives the 1H ICT price-action buys (condition
#     A = unbroken bull OB + fresh bull MSS; condition B = standalone fresh
#     bull MSS near the 20MA). Gated by strategy_params.ict_enabled.
#     Time is fed as a monotonic integer bar index (same convention as
#     SMCEngine); real bar time is tracked by the caller for reports.
#     Ported pieces (ICT.pine line refs):
#       - ZigZag pivots len5 (pivothigh/low 5-left/1-right)  -> 344-419
#       - Market Structure Shift (MSS) + BOS                 -> 466-517
#       - Order Blocks via swings(len10) + breaker mitigation -> 316-333, 858-929
# =====================================================================
ICT_BULL_MSS = 1
ICT_BEAR_MSS = 2
ICT_BULL_BOS = 3
ICT_BEAR_BOS = 4
ICT_BULL_LIQ_SWEEP = 5
ICT_BEAR_LIQ_SWEEP = 6
_ICT_NAME = {ICT_BULL_MSS: "BULL_MSS", ICT_BEAR_MSS: "BEAR_MSS",
             ICT_BULL_BOS: "BULL_BOS", ICT_BEAR_BOS: "BEAR_BOS",
             ICT_BULL_LIQ_SWEEP: "BULL_LIQ_SWEEP", ICT_BEAR_LIQ_SWEEP: "BEAR_LIQ_SWEEP"}


class IctEv:
    __slots__ = ("kind", "level", "mss_hi", "mss_lo", "brk_hi", "brk_lo", "t")

    def __init__(self, kind, level, mss_hi, mss_lo, brk_hi, brk_lo, t):
        self.kind = kind; self.level = level
        self.mss_hi = mss_hi; self.mss_lo = mss_lo
        self.brk_hi = brk_hi; self.brk_lo = brk_lo; self.t = t

    def is_bull(self):
        return self.kind in (ICT_BULL_MSS, ICT_BULL_BOS)

    def is_mss(self):
        return self.kind in (ICT_BULL_MSS, ICT_BEAR_MSS)


class IctOB:
    __slots__ = ("top", "btm", "loc", "breaker", "break_loc", "ob_vol", "vol_ratio", "ob_strength")

    def __init__(self, top, btm, loc, ob_vol=0.0, vol_ratio=0.0, ob_strength=0.0):
        self.top = top; self.btm = btm; self.loc = loc
        self.breaker = False; self.break_loc = None
        self.ob_vol = float(ob_vol)
        self.vol_ratio = float(vol_ratio)
        self.ob_strength = float(ob_strength)


class IctLiquidity:
    """Causal Equal-Highs (EQH, bull=False) / Equal-Lows (EQL, bull=True) liquidity pool."""
    __slots__ = ("bull", "level", "start_t", "end_t", "touches", "swept", "sweep_t")

    def __init__(self, bull, level, start_t, end_t, touches=2):
        self.bull = bool(bull)
        self.level = float(level)
        self.start_t = start_t
        self.end_t = end_t
        self.touches = int(touches)
        self.swept = False
        self.sweep_t = None


class IctSweep:
    """Causal liquidity sweep event (wick pierces active EQH/EQL pool and closes back inside)."""
    __slots__ = ("kind", "level", "wick", "close", "t")

    def __init__(self, kind, level, wick, close, t):
        self.kind = kind
        self.level = float(level)
        self.wick = float(wick)
        self.close = float(close)
        self.t = t


class IctFVG:
    """A 3-bar Fair Value Gap (ICT.pine 'FVG' variant). For a BULL FVG top=low[0],
    btm=high[2] (the displacement gapped price UP, leaving an unfilled demand band
    [btm, top] below current price); for a BEAR FVG top=low[2], btm=high[0]. `active`
    stays True until the gap is fully traded back through (bull: low<btm; bear:
    high>top). Reusable across timeframes (pre-market pullback entry + intraday)."""
    __slots__ = ("bull", "top", "btm", "loc", "active")

    def __init__(self, bull, top, btm, loc):
        self.bull = bull; self.top = top; self.btm = btm
        self.loc = loc; self.active = True


class ICTEngine:
    def __init__(self, len_zz=5, len_ob=10, max_ob=20):
        self.len_zz = len_zz
        self.len_ob = len_ob
        self.max_ob = max_ob
        self.cap = len_ob * 40 + 200
        self.warming = True

        self.at_open = []; self.at_high = []; self.at_low = []
        self.at_close = []; self.at_time = []; self.at_vol = []

        # ZigZag deques, index 0 = head (most recent). pre-seed length 2 with
        # neutral d=0 so get(2)-style access never indexes past the end early.
        self.zz_d = [0, 0]
        self.zz_x = [None, None]
        self.zz_y = [0.0, 0.0]

        # MSS persistent direction (Pine var MSS.dir; -1/0/1)
        self.mss_dir = 0

        # OB swing detector state (swings(len_ob), independent of the ZigZag)
        self.ob_os = None
        self.ob_top_y = 0.0; self.ob_top_x = None; self.ob_top_crossed = True
        self.ob_btm_y = 0.0; self.ob_btm_x = None; self.ob_btm_crossed = True

        self.bull_obs = []        # index 0 = most recent IctOB
        self.bear_obs = []

        # Fair Value Gaps (ICT.pine FVG variant; index 0 = most recent IctFVG).
        # Reusable for the pre-market pullback entry and future intraday timeframes.
        self.bull_fvgs = []
        self.bear_fvgs = []
        self._imb_up_prev = False     # imbalanceUP held on the previous bar (merge)
        self._imb_dn_prev = False

        self.last_events = []
        self.liq_pools = []           # causal EQH/EQL pools (most recent first)
        self.last_sweeps = []         # causal liquidity sweep events emitted on last bar
        self._atr_val = 0.0
        self._atr_n = 0

    # ---- rolling buffer ----
    def _append(self, o, h, l, c, t, vol=0.0):
        prev_c = self.at_close[-1] if self.at_close else o
        tr = max(h - l, abs(h - prev_c), abs(l - prev_c))
        self._atr_n += 1
        if self._atr_n <= 14:
            self._atr_val = ((self._atr_val * (self._atr_n - 1)) + tr) / float(self._atr_n)
        else:
            self._atr_val = (self._atr_val * 13.0 + tr) / 14.0
        self.at_open.append(o); self.at_high.append(h); self.at_low.append(l)
        self.at_close.append(c); self.at_time.append(t); self.at_vol.append(max(0.0, float(vol or 0.0)))
        if len(self.at_close) > self.cap:
            rem = len(self.at_close) - self.cap
            del self.at_open[:rem]; del self.at_high[:rem]; del self.at_low[:rem]
            del self.at_close[:rem]; del self.at_time[:rem]; del self.at_vol[:rem]

    def _hir(self, frm, to):
        return max(self.at_high[frm:to + 1])

    def _lor(self, frm, to):
        return min(self.at_low[frm:to + 1])

    # ---- ZigZag (pivots len5) ----
    def _zz_push(self, d, x, y):
        self.zz_d.insert(0, d); self.zz_x.insert(0, x); self.zz_y.insert(0, y)
        if len(self.zz_d) > 50:
            self.zz_d.pop(); self.zz_x.pop(); self.zz_y.pop()

    def _zz_get_d(self, i):
        return self.zz_d[i] if i < len(self.zz_d) else 0

    def _zz_get_y(self, i):
        return self.zz_y[i] if i < len(self.zz_y) else 0.0

    def _update_zz(self, b):
        # ta.pivothigh(hi,5,1)/pivotlow(lo,5,1): candidate = bar b-1, must be the
        # STRICT extreme over 5 bars to its left (b-6..b-2) and 1 bar right (b).
        cand = b - 1
        ph_val = self.at_high[cand]
        is_ph = (ph_val > self.at_high[b])
        if is_ph:
            for k in range(b - 6, b - 1):
                if not (ph_val > self.at_high[k]):
                    is_ph = False; break
        pl_val = self.at_low[cand]
        is_pl = (pl_val < self.at_low[b])
        if is_pl:
            for k in range(b - 6, b - 1):
                if not (pl_val < self.at_low[k]):
                    is_pl = False; break
        x2 = self.at_time[cand]
        if is_ph:
            d0 = self._zz_get_d(0)
            if d0 < 1:                                  # prev point was a low -> add up-point
                self._zz_push(1, x2, ph_val)
            elif d0 == 1 and ph_val > self.zz_y[0]:     # extend the up-point higher
                self.zz_x[0] = x2; self.zz_y[0] = ph_val
        if is_pl:
            d0 = self._zz_get_d(0)
            if d0 > -1:                                 # prev point was a high -> add down-point
                self._zz_push(-1, x2, pl_val)
            elif d0 == -1 and pl_val < self.zz_y[0]:    # extend the down-point lower
                self.zz_x[0] = x2; self.zz_y[0] = pl_val

    def _mss_lo_for_bull(self, iH):
        # launching swing low = nearest down-ZZ point at/after iH; else OB bottom
        j = iH
        while j < len(self.zz_d):
            if self.zz_d[j] == -1:
                return self.zz_y[j]
            j += 1
        return self.ob_btm_y

    def _mss_hi_for_bear(self, iL):
        j = iL
        while j < len(self.zz_d):
            if self.zz_d[j] == 1:
                return self.zz_y[j]
            j += 1
        return self.ob_top_y

    def _emit(self, kind, level, mss_hi, mss_lo, b):
        if self.warming:
            return
        self.last_events.append(IctEv(kind, level, mss_hi, mss_lo,
                                      self.at_high[b], self.at_low[b],
                                      self.at_time[b]))

    def _update_mss(self, b):
        # Pine switch is first-match-wins; MSS and BOS are mutually exclusive on a
        # bar -> elif chain. A bull MSS only fires flipping dir 0/-1 -> 1; further
        # up-breaks become BOS (used for stop trailing).
        c = self.at_close[b]
        iH = 2 if self._zz_get_d(2) == 1 else 1
        iL = 2 if self._zz_get_d(2) == -1 else 1
        yH = self._zz_get_y(iH); yL = self._zz_get_y(iL)
        if c > yH and self._zz_get_d(iH) == 1 and self.mss_dir < 1:
            self.mss_dir = 1
            self._emit(ICT_BULL_MSS, yH, yH, self._mss_lo_for_bull(iH), b)
        elif c < yL and self._zz_get_d(iL) == -1 and self.mss_dir > -1:
            self.mss_dir = -1
            self._emit(ICT_BEAR_MSS, yL, self._mss_hi_for_bear(iL), yL, b)
        elif self.mss_dir == 1 and c > yH:
            self._emit(ICT_BULL_BOS, yH, yH, self._mss_lo_for_bull(iH), b)
        elif self.mss_dir == -1 and c < yL:
            self._emit(ICT_BEAR_BOS, yL, self._mss_hi_for_bear(iL), yL, b)

    # ---- Order Blocks (swings(len10) + breaker) ----
    def _update_obs(self, b):
        L = self.len_ob
        upper = self._hir(b - L + 1, b)            # ta.highest(L), incl current
        lower = self._lor(b - L + 1, b)
        prev = self.ob_os
        hL = self.at_high[b - L]; lL = self.at_low[b - L]
        if hL > upper:
            self.ob_os = 0
        elif lL < lower:
            self.ob_os = 1
        if self.ob_os == 0 and prev != 0:
            self.ob_top_y = hL; self.ob_top_x = self.at_time[b - L]
            self.ob_top_crossed = False
        if self.ob_os == 1 and prev != 1:
            self.ob_btm_y = lL; self.ob_btm_x = self.at_time[b - L]
            self.ob_btm_crossed = False

        o = self.at_open; c = self.at_close

        def bmax(i):                                # body high (useBody=true default)
            return c[i] if c[i] > o[i] else o[i]

        def bmin(i):                                # body low
            return c[i] if c[i] < o[i] else o[i]

        # Bull OB: close breaks the swing top -> the candle in the leg with the
        # lowest body-low becomes the order block (top=its body-high, btm=body-low).
        if (self.ob_top_x is not None and c[b] > self.ob_top_y
                and not self.ob_top_crossed):
            self.ob_top_crossed = True
            minima = bmin(b - 1); maxima = bmax(b - 1); loc = self.at_time[b - 1]
            span = self.at_time[b] - self.ob_top_x          # == Pine (n - top.x)
            for i in range(1, span):                        # i = 1 .. span-1
                bi = b - i
                if bi < 0:
                    break
                m_lo = bmin(bi)
                if m_lo < minima:
                    minima = m_lo; maxima = bmax(bi); loc = self.at_time[bi]
            ob_vol, vol_ratio, ob_strength = self._ob_volume_metrics(b, bull=True)
            self.bull_obs.insert(0, IctOB(maxima, minima, loc, ob_vol, vol_ratio, ob_strength))
            if len(self.bull_obs) > self.max_ob:
                self.bull_obs.pop()
        for ob in list(self.bull_obs):              # breaker maintenance
            if not ob.breaker:
                if bmin(b) < ob.btm:
                    ob.breaker = True; ob.break_loc = self.at_time[b]
            else:
                if c[b] > ob.top:
                    self.bull_obs.remove(ob)

        # Bear OB: close breaks the swing bottom -> candle with the highest
        # body-high becomes the order block.
        if (self.ob_btm_x is not None and c[b] < self.ob_btm_y
                and not self.ob_btm_crossed):
            self.ob_btm_crossed = True
            maxima = bmax(b - 1); minima = bmin(b - 1); loc = self.at_time[b - 1]
            span = self.at_time[b] - self.ob_btm_x
            for i in range(1, span):
                bi = b - i
                if bi < 0:
                    break
                m_hi = bmax(bi)
                if m_hi > maxima:
                    maxima = m_hi; minima = bmin(bi); loc = self.at_time[bi]
            ob_vol, vol_ratio, ob_strength = self._ob_volume_metrics(b, bull=False)
            self.bear_obs.insert(0, IctOB(maxima, minima, loc, ob_vol, vol_ratio, ob_strength))
            if len(self.bear_obs) > self.max_ob:
                self.bear_obs.pop()
        for ob in list(self.bear_obs):
            if not ob.breaker:
                if bmax(b) > ob.top:
                    ob.breaker = True; ob.break_loc = self.at_time[b]
            else:
                if c[b] < ob.btm:
                    self.bear_obs.remove(ob)

    # ---- Fair Value Gaps (ICT.pine FVG variant) ----
    def _strong_body(self, i):
        """(is_strong_up, is_strong_dn) for bar i: a displacement candle = body
        bigger than the rolling mean body, small wicks (<= 0.36*body each side).
        Mirrors ICT.pine L_bodyUP/L_bodyDN with meanBody = sma(body, len_ob)."""
        o = self.at_open[i]; c = self.at_close[i]
        h = self.at_high[i]; l = self.at_low[i]
        body = abs(c - o)
        if body <= 0:
            return (False, False)
        mx = c if c > o else o
        mn = c if c < o else o
        L = self.len_ob
        j0 = i - L + 1
        if j0 < 0:
            j0 = 0
        s = 0.0; n = 0
        for k in range(j0, i + 1):
            s += abs(self.at_close[k] - self.at_open[k]); n += 1
        mean_body = (s / n) if n else 0.0
        l_body = (h - mx < body * 0.36) and (mn - l < body * 0.36)
        big = body > mean_body and l_body
        return (big and c > o, big and c < o)

    def _update_fvg(self, b):
        """Detect/maintain 3-bar FVGs on the just-closed bar b (uses b, b-1, b-2).
        BULL: middle bar b-1 strong-up AND low[b] > high[b-2] -> gap [high[b-2],low[b]].
        BEAR: middle bar b-1 strong-dn AND high[b] < low[b-2] -> gap [high[b],low[b-2]].
        Consecutive imbalance extends the head box; a gap is dropped once fully
        traded back through (bull: low[b] < btm; bear: high[b] > top)."""
        if b < 3:
            return
        up_mid, dn_mid = self._strong_body(b - 1)
        low0 = self.at_low[b]; high0 = self.at_high[b]
        high2 = self.at_high[b - 2]; low2 = self.at_low[b - 2]
        imb_up = up_mid and (low0 > high2)
        imb_dn = dn_mid and (high0 < low2)
        if imb_up:
            if self._imb_up_prev and self.bull_fvgs:
                f = self.bull_fvgs[0]; f.top = low0; f.btm = high2
            else:
                self.bull_fvgs.insert(0, IctFVG(True, low0, high2, self.at_time[b - 2]))
                if len(self.bull_fvgs) > self.max_ob:
                    self.bull_fvgs.pop()
        if imb_dn:
            if self._imb_dn_prev and self.bear_fvgs:
                f = self.bear_fvgs[0]; f.top = low2; f.btm = high0
            else:
                self.bear_fvgs.insert(0, IctFVG(False, low2, high0, self.at_time[b - 2]))
                if len(self.bear_fvgs) > self.max_ob:
                    self.bear_fvgs.pop()
        self._imb_up_prev = imb_up
        self._imb_dn_prev = imb_dn
        for f in list(self.bull_fvgs):                # bull broken: low pierces bottom
            if low0 < f.btm:
                f.active = False; self.bull_fvgs.remove(f)
        for f in list(self.bear_fvgs):                # bear broken: high pierces top
            if high0 > f.top:
                f.active = False; self.bear_fvgs.remove(f)

    def _ob_volume_metrics(self, b, bull=True):
        """Causal 3-bar displacement volume & institutional strength score (0..100).
        Uses only bars <= b (zero look-ahead)."""
        v0 = self.at_vol[b] if b < len(self.at_vol) else 0.0
        v1 = self.at_vol[b - 1] if b >= 1 else 0.0
        v2 = self.at_vol[b - 2] if b >= 2 else 0.0
        ob_vol = v0 + v1 + v2
        if ob_vol <= 0.0:
            return (0.0, 0.0, 0.0)
        j0 = max(0, b - 19)
        seg = self.at_vol[j0:b + 1]
        avg_v = (sum(seg) / float(len(seg))) if seg else 0.0
        vol_ratio = (ob_vol / (3.0 * avg_v)) if avg_v > 0.0 else 0.0
        hi_v = (v0 + v1) if bull else v2
        lo_v = v2 if bull else (v0 + v1)
        mx = max(hi_v, lo_v)
        strength = (min(hi_v, lo_v) / mx * 100.0) if mx > 0.0 else 0.0
        return (round(ob_vol, 2), round(vol_ratio, 3), round(strength, 2))

    def _update_liquidity(self, b):
        """Causal EQH/EQL clustering from ALREADY-CONFIRMED ZigZag pivots + sweep detection."""
        tol = max(self._atr_val * 0.35, self.at_close[b] * 0.0025)
        if tol <= 0.0:
            return
        # Check if latest confirmed pivot clusters with an earlier same-direction pivot
        if len(self.zz_d) >= 3 and self.zz_d[0] in (1, -1) and self.zz_x[0] is not None:
            cur_d = self.zz_d[0]
            cur_y = self.zz_y[0]
            cur_x = self.zz_x[0]
            bull_pool = (cur_d == -1)   # equal lows -> sell-side liquidity below price
            for k in range(1, min(len(self.zz_d), 14)):
                if self.zz_d[k] != cur_d or self.zz_x[k] is None:
                    continue
                if abs(self.zz_y[k] - cur_y) <= tol:
                    avg_lvl = (self.zz_y[k] + cur_y) * 0.5
                    # Merge into existing active pool if close, else append new pool
                    merged = False
                    for p in self.liq_pools:
                        if (not p.swept) and p.bull == bull_pool and abs(p.level - avg_lvl) <= tol:
                            if p.end_t != cur_x:
                                p.level = (p.level * p.touches + cur_y) / float(p.touches + 1)
                                p.end_t = cur_x
                                p.touches += 1
                            merged = True
                            break
                    if not merged:
                        self.liq_pools.insert(0, IctLiquidity(bull_pool, avg_lvl, self.zz_x[k], cur_x, touches=2))
                        if len(self.liq_pools) > self.max_ob:
                            self.liq_pools.pop()
                    break

        # Detect causal liquidity sweeps on the just-closed bar b
        hi = self.at_high[b]; lo = self.at_low[b]; cl = self.at_close[b]; bt = self.at_time[b]
        for p in self.liq_pools:
            if p.swept:
                continue
            if p.bull and lo < p.level and cl > p.level:
                p.swept = True
                p.sweep_t = bt
                if not self.warming:
                    self.last_sweeps.append(IctSweep(ICT_BULL_LIQ_SWEEP, p.level, lo, cl, bt))
            elif (not p.bull) and hi > p.level and cl < p.level:
                p.swept = True
                p.sweep_t = bt
                if not self.warming:
                    self.last_sweeps.append(IctSweep(ICT_BEAR_LIQ_SWEEP, p.level, hi, cl, bt))

    # ---- driver ----
    def _process_last(self):
        b = len(self.at_close) - 1
        if b < max(6, self.len_ob + 1):
            return
        self._update_zz(b)
        self._update_mss(b)
        self._update_obs(b)
        self._update_fvg(b)
        self._update_liquidity(b)

    def update(self, o, h, l, c, t, vol=0.0):
        self.last_events = []
        self.last_sweeps = []
        self._append(o, h, l, c, t, vol=vol)
        self._process_last()
        return self.last_events

    def warmup_bar(self, o, h, l, c, t, vol=0.0):
        """Warmup feed: build ZZ/MSS/OB/FVG/Liquidity state but emit no events."""
        self._append(o, h, l, c, t, vol=vol)
        self._process_last()

    def finish_warmup(self):
        self.warming = False

    # ---- public accessors for the consumer (run_symbol_strategy) ----
    def fresh_bull_mss(self):
        for ev in self.last_events:
            if ev.kind == ICT_BULL_MSS:
                return ev
        return None

    def fresh_bear_mss(self):
        for ev in self.last_events:
            if ev.kind == ICT_BEAR_MSS:
                return ev
        return None

    def bull_bos(self):
        for ev in self.last_events:
            if ev.kind == ICT_BULL_BOS:
                return ev
        return None

    def bear_bos(self):
        for ev in self.last_events:
            if ev.kind == ICT_BEAR_BOS:
                return ev
        return None

    def last_swing_low(self):
        # most recent confirmed ZigZag swing low -> the higher-low a long stop trails
        for i in range(len(self.zz_d)):
            if self.zz_d[i] == -1:
                return self.zz_y[i]
        return None

    def unbroken_bull_ob_overlapping(self, price):
        for ob in self.bull_obs:
            if not ob.breaker and ob.btm <= price <= ob.top:
                return ob
        return None

    def recent_unbroken_bull_ob(self, price=None):
        # most recent unbroken bull OB; if price given, require price has not broken
        # below its bottom (the OB is still respected -> valid demand zone).
        for ob in self.bull_obs:
            if not ob.breaker and (price is None or price > ob.btm):
                return ob
        return None

    def unbroken_bear_ob_overlapping(self, price):
        for ob in self.bear_obs:
            if not ob.breaker and ob.btm <= price <= ob.top:
                return ob
        return None

    def recent_bull_fvg(self, price=None):
        """Most recent ACTIVE bull FVG. If price is given, require price >= its top
        (the gap sits at/below current price -> a valid pullback demand zone whose
        TOP line price can retrace down to). Used by the pre-market FVG entry."""
        for f in self.bull_fvgs:
            if f.active and (price is None or price >= f.top):
                return f
        return None

    def recent_bear_fvg(self, price=None):
        """Most recent ACTIVE bear FVG (price <= its top -> gap above current price)."""
        for f in self.bear_fvgs:
            if f.active and (price is None or price <= f.top):
                return f
        return None


def eval_tl_long(engine, cur_t, cur_c):
    tl_break = False; tl_align = False
    hi = engine.swing_high_pts()
    if hi is not None:
        t1, y1, t2, y2 = hi
        if y2 < y1:
            lv = line_val(t1, y1, t2, y2, cur_t)
            if cur_c > lv:
                tl_break = True
    lo = engine.swing_low_pts()
    if lo is not None:
        t1, y1, t2, y2 = lo
        if y2 > y1:
            tl_align = True
    return tl_break, tl_align


def trend_line_stop_long(engine, cur_t, cur_c):
    lo = engine.swing_low_pts()
    if lo is None:
        return False
    t1, y1, t2, y2 = lo
    if y2 > y1:
        lv = line_val(t1, y1, t2, y2, cur_t)
        if cur_c < lv:
            return True
    return False


def build_engine(bars, length=50, ilen=5, filter_conf=False, high_precision=False):
    """bars = list of (o,h,l,c). Returns (engine, all_events_with_index).
    Diagnostic helper: feeds the whole history; update() returns trade-scale
    events (swing if high_precision else internal)."""
    eng = SMCEngine(length=length, internal_length=ilen,
                    high_precision=high_precision, filter_conf=filter_conf)
    eng.finish_warmup()      # cold start; events build as bars are fed
    all_ev = []
    for i, (o, h, l, c) in enumerate(bars):
        evs = eng.update(o, h, l, c, i)
        for ev in evs:
            all_ev.append((i, ev))
    return eng, all_ev


def swing_choch_fresh(engine, choch_time, fresh_bars):
    """Swing CHoCH established within the last `fresh_bars` bars.
    Ported from indicators.swing_choch_fresh."""
    if choch_time is None:
        return False
    at = engine.at_time
    n = len(at)
    if n == 0:
        return False
    idx = engine._idx(choch_time)
    shift = (n - 1) - idx
    return 0 <= shift <= fresh_bars


def _coerce_bartime(t):
    """Coerce a md_ex time index entry to a BIGINT-ish stamp, normalized to a
    14-digit YYYYMMDDHHMMSS scale. QMT daily(1D) indices come date-only (8-digit
    YYYYMMDD, e.g. 20251121) while intraday(60m/1H) come 14-digit datetime
    (e.g. 20250925140000); left un-normalized the 8-digit daily stamps are ~1e6
    smaller and sort BELOW all intraday rows on the server (ORDER BY bar_time)
    and Web -> state rows wrongly sink to the bottom. Pad date-only to 14 digits
    so D1 state stamps order consistently with intraday. Epoch values pass thru."""
    v = 0
    try:
        v = int(t)
    except Exception:
        try:
            s = "".join(ch for ch in str(t) if ch.isdigit())
            v = int(s) if s else 0
        except Exception:
            return 0
    if v <= 0:
        return 0
    s = str(v)
    if len(s) == 8 and (s[:2] == "19" or s[:2] == "20"):   # YYYYMMDD -> YYYYMMDD000000
        return v * 1000000
    return v


def _bump_bartime(bt, add_sec):
    """Add `add_sec` seconds to a 14-digit YYYYMMDDHHMMSS stamp (carry-correct via
    epoch round-trip). Used to give same-bar timeline events distinct, ordered
    second-stamps so a within-bar 'close then re-enter' shows ordering on the Web. Only
    intraday 14-digit stamps are bumped; 8-digit/epoch/other forms pass through."""
    if add_sec <= 0:
        return bt
    try:
        s = str(int(bt))
    except Exception:
        return bt
    if len(s) != 14:
        return bt
    try:
        y, mo, d = int(s[0:4]), int(s[4:6]), int(s[6:8])
        hh, mm, ss = int(s[8:10]), int(s[10:12]), int(s[12:14])
        ep = time.mktime((y, mo, d, hh, mm, ss, 0, 0, -1)) + add_sec
        return int(time.strftime("%Y%m%d%H%M%S", time.localtime(ep)))
    except Exception:
        return bt


def _order_same_bar_seconds(sigs):
    """Re-stamp a per-symbol timeline so multiple events on the SAME bar_time get
    incrementing seconds in list order (1st keeps the bar stamp, 2nd +1s, ...). Makes
    a within-bar sequence (e.g. stop_loss then entry) distinguishable + ordered on the
    Web. Deterministic (timeline order is stable) -> idempotent across re-reports."""
    seen = {}
    for s in sigs:
        bt = int(s.get("bar_time", 0) or 0)
        k = seen.get(bt, 0)
        if k > 0:
            s["bar_time"] = _bump_bartime(bt, k)
        seen[bt] = k + 1
    return sigs


def _bar_ms(t):
    """Coerce a md_ex time index entry to ms-epoch. Handles ms-epoch passthrough
    and YYYYMMDD / YYYYMMDDHHMM[SS] digit stamps (-> local-time ms). Used to stamp
    daily-T history records at the real bar time so re-runs de-dup and dates render
    correctly on the server (which treats bar_time as ms-epoch)."""
    try:
        v = int(t)
    except Exception:
        try:
            s = "".join(ch for ch in str(t) if ch.isdigit())
            v = int(s) if s else 0
        except Exception:
            return 0
    if v <= 0:
        return 0
    s = str(v)
    if len(s) in (8, 12, 14) and (s[:2] == "19" or s[:2] == "20"):
        s14 = (s + "000000")[:14]
        try:
            return int(time.mktime(time.strptime(s14, "%Y%m%d%H%M%S")) * 1000)
        except Exception:
            return 0
    return v   # already ms-epoch


def _rsi_series(closes, period):
    """Wilder's RSI over `closes`. Returns a list aligned to closes; entries before
    enough data (index < period) are None."""
    n = len(closes)
    out = [None] * n
    if n < period + 1:
        return out
    gains = 0.0; losses = 0.0
    for i in range(1, period + 1):
        ch = closes[i] - closes[i - 1]
        if ch >= 0:
            gains += ch
        else:
            losses += -ch
    ag = gains / period; al = losses / period

    def _val(ag, al):
        if al == 0:
            return 100.0
        rs = ag / al
        return 100.0 - 100.0 / (1.0 + rs)

    out[period] = _val(ag, al)
    for i in range(period + 1, n):
        ch = closes[i] - closes[i - 1]
        g = ch if ch > 0 else 0.0
        l = -ch if ch < 0 else 0.0
        ag = (ag * (period - 1) + g) / period
        al = (al * (period - 1) + l) / period
        out[i] = _val(ag, al)
    return out


def dayt_stop_abs(sp):
    """Daily-T upside stop distance (yuan) as a single best-fit % of the sell price,
    clamped to [DAYT_STOP_MIN, DAYT_STOP_MAX]. 0.1% is the least-squares fit to the
    operator's tiered loss caps and never breaches them; the clamp keeps cheap stocks at
    a usable ~0.05 floor and pricey stocks at a 0.20 ceiling. Rounded to the 0.01 tick."""
    d = round(sp * DAYT_STOP_PCT, 2)
    if d < DAYT_STOP_MIN:
        d = DAYT_STOP_MIN
    elif d > DAYT_STOP_MAX:
        d = DAYT_STOP_MAX
    return d


def _dayt_exec_5m(si, n, stop_px, closes, bars, times):
    """Buy-back execution on 5m bars (fallback when 1m bars are unavailable): from the
    bar after the sell, stop (high touch) vs MA20 (low touch), stop wins a same-bar tie.
    Returns ('buy', ts_ms, px) or None."""
    for j in range(si + 1, n):
        o, h, l, c = bars[j]
        if h >= stop_px:                         # price touched sp+stop -> fill at the stop
            return ("buy", times[j] if j < len(times) else 0, stop_px)
        if j >= DAYT_MA_SLOW - 1:
            ma20 = sum(closes[j - DAYT_MA_SLOW + 1:j + 1]) / DAYT_MA_SLOW
            if l <= ma20:                        # price dipped to MA20 -> fill at MA20
                return ("buy", times[j] if j < len(times) else 0, ma20)
    return None


def _dayt_exec_1m(si, n, stop_px, closes, times, bars1, times1):
    """Buy-back execution on 1m bars: walk them in time order, but only those whose 5m
    bucket is AFTER the sell bar. MA20 is the mean of the last DAYT_MA_SLOW COMPLETED 5m
    closes -- a horizontal step that updates every 5m (no look-ahead; matches a live 5m
    MA20 line). First level TOUCHED wins (stop via high, MA20 via low); same 1m bar both
    touched -> stop (conservative). This resolves the same-5m-bar stop-vs-MA20 ordering
    the 5m path cannot. Returns ('buy', ts_ms, px) or None."""
    jj = 0
    for k in range(len(times1)):
        t1 = times1[k]
        while jj + 1 < n and times[jj + 1] <= t1:    # 5m bucket containing this 1m bar
            jj += 1
        if jj <= si:                                 # still in/at the sell bucket -> wait
            continue
        o1, h1, l1, c1 = bars1[k]
        if h1 >= stop_px:                            # stop touched this 1m bar -> stop wins
            return ("buy", t1, stop_px)
        if jj >= DAYT_MA_SLOW:                        # >= 20 completed 5m closes (0..jj-1)
            ma20 = sum(closes[jj - DAYT_MA_SLOW:jj]) / DAYT_MA_SLOW
            if l1 <= ma20:
                return ("buy", t1, ma20)
    return None


def _dayt_stop_yuan(sell_px):
    """Tiered absolute stop cap for the T buy-back (mai-fei guard). Sell price < 100 yuan
    -> DAYT_STOP_LO_YUAN (0.5); >= 100 yuan -> DAYT_STOP_HI_YUAN (0.25)."""
    return DAYT_STOP_LO_YUAN if float(sell_px) < DAYT_STOP_SPLIT else DAYT_STOP_HI_YUAN


def _dayt_momentum_day(bars, times, force_eod, code=None, prev_close=None,
                       up_trig=None, dip_trig=None):
    """SELL-FIRST intraday-T on 1-minute bars. Returns (kind, events) where kind is
    'high' | 'dip' | None and events is [] / [('sell',ts,px)] / [('sell',..),('buy',..)].
    At most ONE round/day per symbol -- whichever direction triggers FIRST wins.
    up_trig / dip_trig (percent) override DAYT_UP_TRIG / DAYT_DN_TRIG when given (WEB-tunable).
      HIGH-T (spike, sell-first): 3-bar rise >= up_trig% (not limit-up) -> SELL @ close;
        buy back OCO -- LOW <= sell*(1-DAYT_UP_RETRACE%) profit, or HIGH >= sell+stop (0.5)
        stop (same-bar tie -> stop); else force_eod close.
      DIP-T (opposite, buy-first, normalised sell-first): 3-bar drop >= dip_trig% (not
        limit-down, not below the structure low) -> BUY @ close; SELL when the day's
        gain returns to 0% (price back to prev_close) -- i.e. HIGH >= prev_close; if
        prev_close is unknown/<=buy, fall back to buy*(1+DAYT_DN_REBOUND%); else force_eod
        close. Emitted [('sell',t_exit,sell_px),('buy',t_exit+1,buy_px)] for the server pairing."""
    n = len(bars)
    w = DAYT_MOM_WIN
    if n < w + 2:
        return (None, [])
    ut = float(up_trig) if up_trig else DAYT_UP_TRIG
    dt = float(dip_trig) if dip_trig else DAYT_DN_TRIG
    closes = [b[3] for b in bars]
    band = _price_band(code) if code else 0.10
    lim_up = prev_close * (1.0 + band) if prev_close and prev_close > 0 else None
    lim_dn = prev_close * (1.0 - band) if prev_close and prev_close > 0 else None
    for i in range(w, n):
        base = closes[i - w]
        if base <= 0:
            continue
        ret3 = closes[i] / base - 1.0
        px = closes[i]
        ti = times[i] if i < len(times) else 0
        # ---- HIGH-T: spike up -> sell first ----
        if ret3 >= ut / 100.0:
            if lim_up is not None and px >= lim_up * (1.0 - DAYT_LIMIT_GUARD):
                continue                                   # at/near limit-up -> let it run
            sp = px
            prof = sp * (1.0 - DAYT_UP_RETRACE / 100.0)    # profit buy-back target (lower)
            stop = sp + _dayt_stop_yuan(sp)                # yuan stop (mai-fei guard)
            for j in range(i + 1, n):
                hi = bars[j][1]; lo = bars[j][2]
                tj = times[j] if j < len(times) else ti
                if hi >= stop:
                    return ("high", [("sell", ti, sp), ("buy", tj, stop)])
                if lo <= prof:
                    return ("high", [("sell", ti, sp), ("buy", tj, prof)])
            if force_eod:
                return ("high", [("sell", ti, sp), ("buy", times[-1] if times else ti, closes[-1])])
            return ("high", [("sell", ti, sp)])
        # ---- DIP-T: spike down -> buy first (normalised sell-first) ----
        if DAYT_DIP_ENABLED and ret3 <= -dt / 100.0:
            if lim_dn is not None and px <= lim_dn * (1.0 + DAYT_LIMIT_GUARD):
                continue                                   # at/near limit-down -> falling knife
            lo0 = max(0, i - DAYT_STRUCT_LOOK)
            struct_low = min((bars[k][2] for k in range(lo0, i - w + 1)), default=px)
            if px < struct_low:                            # broke the prior structure low -> skip
                continue
            bp = px                                        # BUY the dip
            # SELL when the day's gain returns to 0% = price back to prev_close (above buy);
            # if prev_close unknown/<=buy, fall back to a rebound %.
            if prev_close and prev_close > bp:
                target = prev_close
            else:
                target = bp * (1.0 + DAYT_DN_REBOUND / 100.0)
            for j in range(i + 1, n):
                if bars[j][1] >= target:                   # high touched target -> sell (exit)
                    te = times[j] if j < len(times) else ti
                    return ("dip", [("sell", te, target), ("buy", te + 1, bp)])
            if force_eod:                                  # no stop; settle at close
                te = times[-1] if times else ti
                return ("dip", [("sell", te, closes[-1]), ("buy", te + 1, bp)])
            return ("dip", [])                             # open long, no exit yet (live carries)
    return (None, [])


def _dayt_strategy_day(bars, times, force_eod, bars1=None, times1=None, code=None, prev_close=None,
                       up_trig=None, dip_trig=None):
    """Dispatch the daily-T rule. Returns (kind, events): kind='high'|'dip'|None.
    DAYT_RULE='momentum' (default) -> 3-min momentum on 1m bars (bars1) when available;
    'rsi' -> the legacy 5m RSI/MA rule (always high-T). up_trig/dip_trig = WEB-tunable %."""
    if DAYT_RULE == "momentum":
        if bars1 and times1 and len(bars1) == len(times1):
            return _dayt_momentum_day(bars1, times1, force_eod, code, prev_close, up_trig, dip_trig)
        return _dayt_momentum_day(bars, times, force_eod, code, prev_close, up_trig, dip_trig)
    return ("high", _dayt_rsi_day(bars, times, force_eod, bars1, times1))


def _dayt_rsi_day(bars, times, force_eod, bars1=None, times1=None):
    """Legacy RSI/MA daily-T rule (kept for DAYT_RULE='rsi' reversibility). Returns at
    most one round: [] / [('sell',ts,sp)] / [('sell',ts,sp),('buy',ts,bp)]."""
    n = len(bars)
    closes = [b[3] for b in bars]
    if n < DAYT_RSI_PERIOD + 2:
        return []
    rsi = _rsi_series(closes, DAYT_RSI_PERIOD)
    # --- SELL: RSI overbought then pulls back from peak (close-based signal) ---
    si = None; peak = None
    for i in range(n):
        r = rsi[i]
        if r is None:
            continue
        if r > DAYT_RSI_OB:
            peak = r if peak is None else (r if r > peak else peak)
        if peak is not None and r <= peak - DAYT_RSI_PULLBACK:
            si = i; break
    if si is None:
        return []
    sp = closes[si]
    stop_px = sp + dayt_stop_abs(sp)             # buy-STOP level (tiered loss cap)
    out = [("sell", times[si] if si < len(times) else 0, sp)]
    # --- BUY back: 1m execution when available, else 5m; EOD guarantee ---
    if bars1 and times1 and len(bars1) == len(times1):
        ev = _dayt_exec_1m(si, n, stop_px, closes, times, bars1, times1)
    else:
        ev = _dayt_exec_5m(si, n, stop_px, closes, bars, times)
    if ev is not None:
        out.append(ev); return out
    if force_eod:                                # guarantee buy-back at the day's close
        if bars1 and times1:
            out.append(("buy", times1[-1], bars1[-1][3]))
        else:
            out.append(("buy", times[-1] if times else 0, closes[-1]))
    return out



# =====================================================================
# 4b. SYMBOL STRATEGY  (faithful port of core/strategy.py; long-only)
#   process() consumes INTERNAL-scale trade events; swing CHoCH is the HTF
#   overlay. Emits intents: enter / add / move_stop / close. Decoupled from
#   broker -> the strong client executes them, the thin client follows them.
# =====================================================================
class SymbolStrategy:
    def __init__(self, symbol, engine, cfg):
        self.symbol = symbol
        self.engine = engine
        self.cfg = cfg
        self.L_await_first_bos = False
        self.L_choch_min = 0.0
        self.L_prev_bos_min = 0.0
        self.L_add_count = 0
        self.L_pyr_fraction = 1.0
        self.L_sl = 0.0
        self.L_tp = 0.0
        self.L_active = False
        self.last_reject = None   # (bar_index, reason) of the latest filtered would-be entry

    def _p(self, k, d):
        return self.cfg.p(k, d)

    def process(self, events, cur_t, cur_c, closes, has_long):
        intents = []
        if not has_long:
            self.L_active = False
        for ev in events:
            kind = ev.kind
            if kind == EV_BULL_CHOCH:
                self.L_await_first_bos = True
                self.L_choch_min = ev.rmin
            elif kind == EV_BEAR_CHOCH:
                if self._p("rev_choch_close", True) and has_long:
                    intents.append({"act": "close", "symbol": self.symbol,
                                    "reason": "rev_choch", "price": cur_c, "sl": self.L_sl})
                    has_long = False; self.L_active = False
                self.L_await_first_bos = False
            elif kind == EV_BULL_BOS:
                if not has_long and self._p("allow_long", True):
                    first_bos = self.L_await_first_bos
                    htf_bull = self._p("htf_overlay", True) and self.engine.sw_choch_dir == 1
                    self.L_await_first_bos = False
                    if first_bos or htf_bull:
                        intent = self._try_enter_long(ev, htf_bull, cur_t, cur_c, closes)
                        if intent is not None:
                            intents.append(intent)
                            has_long = True
                elif has_long:
                    intents.extend(self._on_new_bos_long(ev, cur_c, closes))
            elif kind == EV_BEAR_BOS:
                if self._p("rev_bos_close", False) and has_long:
                    intents.append({"act": "close", "symbol": self.symbol,
                                    "reason": "rev_bos", "price": cur_c, "sl": self.L_sl})
                    has_long = False; self.L_active = False
        return intents

    def _try_enter_long(self, ev, htf_bull, cur_t, cur_c, closes):
        emaf = int(self._p("ema_fast", 21)); emam = int(self._p("ema_mid", 55))
        emas = int(self._p("ema_slow", 144))
        # record WHY a would-be first-BOS entry gets filtered out (EMA/trend/RR) so the
        # WEB trade record can show "would-be entry filtered by X". Cleared on entry.
        if self._p("ema_filter", True) and not htf_bull:
            if not ema_bull(closes, emaf, emam, emas):
                self.last_reject = (cur_t, "ema_filter"); return None
        tl_break, tl_align = eval_tl_long(self.engine, cur_t, cur_c)
        if self._p("trend_filter", True) and not tl_break and not tl_align and not htf_bull:
            self.last_reject = (cur_t, "trend_filter"); return None
        entry = cur_c
        sl = ev.rmin
        sl_dist = entry - sl
        if sl_dist <= 0:
            self.last_reject = (cur_t, "sl_invalid"); return None
        B = ev.level
        if htf_bull:                                   # case 3: swing overlay
            if swing_choch_fresh(self.engine, self.engine.sw_choch_time,
                                 int(self._p("htf_fresh_bars", 20))):
                hB = self.engine.sw_choch_level
                hA = self.engine.sw_choch_rmin
                tp = hB + (hB - hA)
            else:
                tp = B + (B - self.L_choch_min)
            case = 3
        elif tl_break:                                 # case 2: trend-line break
            tp = B + (B - self.L_choch_min); case = 2
        else:                                          # case 1: first BOS
            tp = B + (B - self.L_choch_min); case = 1
        if self._p("use_min_rr", False):
            rr = (tp - entry) / sl_dist if sl_dist > 0 else 0
            if rr < float(self._p("min_rr", 1.5)):
                self.last_reject = (cur_t, "min_rr"); return None
        self.last_reject = None                            # entry accepted -> clear
        self.L_active = True
        self.L_await_first_bos = False
        self.L_sl = sl
        self.L_tp = tp
        self.L_prev_bos_min = ev.rmin
        self.L_add_count = 0
        self.L_pyr_fraction = 1.0
        return {"act": "enter", "symbol": self.symbol, "entry": entry, "sl": sl,
                "tp": tp, "case": case, "risk_dist": sl_dist, "price": entry}

    def _on_new_bos_long(self, ev, cur_c, closes):
        intents = []
        entry = cur_c
        if self._p("bos_trail", True):
            new_sl = ev.rmin
            self.L_tp = ev.level + (ev.level - self.L_prev_bos_min)
            if new_sl > self.L_sl:                     # emit ONLY on a real ratchet-up
                prev_sl = self.L_sl                    # (no signal when the stop would not rise)
                self.L_sl = new_sl
                intents.append({"act": "move_stop", "symbol": self.symbol,
                                "prev_sl": prev_sl, "sl": self.L_sl, "tp": self.L_tp,
                                "price": entry})
        # Pyramiding (per-stock PoolEntry overrides the account-level bos_add):
        #   auto_add (default off) -> while holding, a new BOS adds; else BOS only
        #   adjusts the stop (move_stop above). max_add_count (default 3) caps it.
        #   add_mode: shrink=half of last buy/add, equal=same, grow=2x of last.
        #   A fresh buy after a full exit always goes via the entry cycle.
        pe = self.cfg.pool_entry(self.symbol) or {}
        add_on = pe.get("auto_add") if pe.get("auto_add") is not None else self._p("bos_add", False)
        if add_on:
            limit = int(pe.get("max_add_count", self._p("bos_add_limit", 3)) or 3)
            if limit <= 0 or self.L_add_count < limit:
                emaf = int(self._p("ema_fast", 21)); emam = int(self._p("ema_mid", 55))
                emas = int(self._p("ema_slow", 144))
                ok = (not self._p("ema_filter", True)) or ema_bull(closes, emaf, emam, emas)
                if ok:
                    mode = str(pe.get("add_mode") or self._p("add_mode", "equal"))
                    if mode == "shrink":
                        self.L_pyr_fraction /= 2.0            # half of last
                    elif mode == "grow":
                        self.L_pyr_fraction *= 2.0            # double of last
                    else:
                        mode = "equal"; self.L_pyr_fraction = 1.0   # same as entry
                    frac = self.L_pyr_fraction
                    sl_dist = max(entry - self.L_sl, 0.0)
                    intents.append({"act": "add", "symbol": self.symbol, "entry": entry,
                                    "sl": self.L_sl, "tp": self.L_tp, "mode": mode,
                                    "fraction": frac, "risk_dist": sl_dist, "price": entry})
                    self.L_add_count += 1
        self.L_prev_bos_min = ev.rmin
        return intents

    def check_trend_line_stop(self, cur_t, cur_c, has_long):
        if not self._p("trend_line_stop", True) or not has_long:
            return None
        if trend_line_stop_long(self.engine, cur_t, cur_c):
            self.L_active = False
            return {"act": "close", "symbol": self.symbol,
                    "reason": "trend_line_stop", "price": cur_c, "sl": self.L_sl}
        return None


def _per_stock_alloc_ratio(cfg, entry_px, sl_px, pe=None):
    """Intended per-stock capital allocation as an account fraction (0..1).
    Sizing model is PARALLEL (both apply when non-zero, 0 = that control off):
      - per_stock_capital_ratio% = position cap (max share of capital);
      - per_stock_risk_ratio%    = risk-based size so the stop-loss equals risk%
        of capital -> risk% * entry/(entry-stop).
    Both set -> risk-sized THEN capped by the capital ratio (so a tight stop can't
    eat the whole book -> diversification holds). Only capital set -> that share.
    Only risk set -> risk-sized. Neither (or risk w/o a usable stop) -> default 5%.
    Always also capped by the pool max_capital_ratio override / 100% of capital."""
    try:
        cr = float(cfg.p("per_stock_capital_ratio", 0) or 0) / 100.0   # 0 = off (position cap)
    except Exception:
        cr = 0.0
    try:
        rr = float(cfg.p("per_stock_risk_ratio", 0) or 0) / 100.0      # 0 = off (risk sizing)
    except Exception:
        rr = 0.0
    try:
        ep = float(entry_px or 0); sp = float(sl_px or 0)
    except Exception:
        ep = sp = 0.0
    risk_r = rr * ep / (ep - sp) if (rr > 0 and ep > 0 and 0 < sp < ep) else None
    if cr > 0 and risk_r is not None:
        ratio = min(risk_r, cr)                       # parallel: risk-sized, capped by capital share
    elif cr > 0:
        ratio = cr                                    # only capital cap set
    elif risk_r is not None:
        ratio = risk_r                                # only risk sizing set
    else:
        ratio = 0.05                                  # both off (or stop unusable) -> default 5%
    cap = 1.0
    if pe:
        try:
            mcr = float(pe.get("max_capital_ratio", 0) or 0) / 100.0
            if mcr > 0:
                cap = mcr
        except Exception:
            pass
    if ratio < 0:
        ratio = 0.0
    return ratio if ratio < cap else cap


def _is_suspect_bar(o, h, l, c, prev_o, prev_c):
    """Decision #8 (entry-price refinement, applies to BOTH ICT and SMC entries):
    a 'weak' breakout candle that signals a likely pullback before continuation,
    so the executor should wait with a mid-range limit instead of chasing. Two
    shapes:
      - long upper wick / shooting star: upper shadow >= 2x the real body, or
      - big bearish candle: real body >= 2x the PRIOR candle's body and close<open.
    Returns True if the breakout candle looks suspect."""
    body = abs(c - o)
    upper = h - (c if c > o else o)
    if body > 0 and upper >= 2.0 * body:
        return True
    prev_body = abs(prev_c - prev_o)
    if c < o and prev_body > 0 and body >= 2.0 * prev_body:
        return True
    return False


def run_symbol_strategy(cfg, symbol, bars, times, pe=None, broker_cost=0.0,
                        d1_ma20=None, owned=False):
    """Replay engine+strategy over the bar history (warmup then update),
    tracking a VIRTUAL long position to drive the state machine. Returns
    (timeline, last_intents):
      timeline    = every intent over history, each augmented with
                    bar_index + time (real stamp) -> the signal stream.
      last_intents= intents fired on the final bar -> actionable now.
    Engine is fed integer bar index as time (robust, monotonic); the real
    md_ex time index is carried separately for reporting only.

    PRICE-LEVEL stops (gated by switches, per user 2026-06-16):
      - structural stop  (PoolEntry.auto_sl): when the bar LOW pierces the
        strategy stop L_sl (set at entry, ratcheted up by new BOS) -> emit a
        full close, reason 'sl_hit' (price-hit stop). No take-profit by default.
      - ATR dynamic stop (strategy_params.enable_atr_stop + m_atr): a stop
        line close - m_atr*ATR that ratchets up; when LOW pierces it -> emit a
        PARTIAL close of trail_ratio (per-stock, else account default), reason
        'atr_stop'; rest rides on. Fires once per position.
      - take-profit      (PoolEntry.auto_tp, off by default): bar HIGH reaches
        L_tp -> full close, reason 'tp_hit' (price-hit take-profit)."""
    sl = int(cfg.p("swing_length", 50))
    il = int(cfg.p("internal_length", 5))
    hp = bool(cfg.p("high_precision", HIGH_PRECISION))   # default SWING (main signal)
    fc = bool(cfg.p("filter_conf", False))
    eng = SMCEngine(length=sl, internal_length=il, high_precision=hp, filter_conf=fc)
    strat = SymbolStrategy(symbol, eng, cfg)
    warmup_n = max(sl * 2, 60)
    # ---- ICT price-action engine (INDEPENDENT of SMC; gated by ict_enabled) ----
    # Fed the same bars in parallel. Drives the two 1H ICT buys (condition A =
    # unbroken bull OB + fresh bull MSS; condition B = standalone fresh bull MSS
    # near the 20MA). When ict_on is False the entire ICT branch is skipped, so
    # the SMC-only signal stream is unchanged (zero regression).
    pe = pe or {}
    if pe.get("ict_enabled") is not None:
        ict_on = bool(pe.get("ict_enabled"))
    else:
        ict_on = bool(cfg.p("ict_enabled", True))
    ieng = ICTEngine() if ict_on else None
    ict_ma_h = int(cfg.p("ict_ma_60m", 20))   # 60m MA for condition B price filter
    pos_owner = None                          # 'smc'/'ict' -> which logic manages the pos
    # ---- price-stop switches (gated) -------------------------------
    auto_sl = bool(pe.get("auto_sl", False))
    auto_tp = bool(pe.get("auto_tp", False))
    # ATR trailing stop gate: per-stock auto_trail overrides the
    # account-level enable_atr_stop. If the stock specifies auto_trail use it;
    # else fall back to the account switch (off -> no trailing stop).
    if pe.get("auto_trail") is not None:
        enable_atr = bool(pe.get("auto_trail"))
    else:
        enable_atr = bool(cfg.p("enable_atr_stop", False))
    # MA stop: 60m MA_fast < MA_slow -> close. Account-level ONLY (per-stock override
    # removed, 221) and DEFAULT OFF per user. One toggle in the WEB risk page.
    ma_stop_on = bool(cfg.p("ma_stop", False))
    ma_fast = int(cfg.p("ma_fast", 5)); ma_slow = int(cfg.p("ma_slow", 60))
    # MA entry gate: account-level ONLY (per-stock override removed, 221). When on, an
    # entry with 60m MA_fast < MA_slow is blocked -> tag it so the Web greys it.
    gate_ma_on = bool(cfg.p("gate_ma", True))
    # Swing-CHoCH entry (large-cycle): when FLAT, a fresh SWING bull CHoCH is taken
    # as a first-BOS buy (per-stock override of account swing_entry).
    if pe.get("swing_entry") is not None:
        swing_entry = bool(pe.get("swing_entry"))
    else:
        swing_entry = bool(cfg.p("swing_entry", True))
    # swing-entered positions: manage on the SWING scale only (default on)
    if pe.get("swing_only_stop") is not None:
        swing_only_stop = bool(pe.get("swing_only_stop"))
    else:
        swing_only_stop = bool(cfg.p("swing_only_stop", True))
    if pe.get("swing_only_exit") is not None:
        swing_only_exit = bool(pe.get("swing_only_exit"))
    else:
        swing_only_exit = bool(cfg.p("swing_only_exit", True))
    m_atr = float(cfg.p("m_atr", 2.0))
    atr_p = int(cfg.p("atr_period", 14))
    tr_ratio = pe.get("trail_ratio", None)               # per-stock %, else account default
    if tr_ratio is None:
        tr_ratio = cfg.p("trail_ratio", 50)
    try:
        tr_ratio = float(tr_ratio) / 100.0
    except Exception:
        tr_ratio = 0.5
    # ATR partial-close size is a FRACTION OF THE ORIGINAL POSITION, expressed
    # as account ratio: e.g. position=5% of capital, trail_ratio=50% -> 2.5%.
    pos_ratio = float(cfg.p("per_stock_capital_ratio", 5)) / 100.0
    if pe.get("max_capital_ratio"):                      # per-stock position cap overrides
        try:
            pos_ratio = float(pe.get("max_capital_ratio")) / 100.0
        except Exception:
            pass
    atr_close_ratio = pos_ratio * tr_ratio               # e.g. 0.05 * 0.5 = 0.025
    # ---- incremental Wilder ATR (ready well before any entry) ------
    atr_val = 0.0
    tr_seed = []
    prev_c = None
    # ---- per-position ATR-stop state -------------------------------
    atr_done = False
    atr_lvl = 0.0
    entry_px = 0.0          # entry price of current position (for profit-only trail)
    entry_day = None        # trading day (YYYYMMDD) of entry -> A-share T+1 gate
    pending = None          # same-day close deferred to next trading day's open
    pos_qr = 0.0            # remaining position size (account ratio) for close qty
    prev_swt = None         # last seen swing-CHoCH time (detect a FRESH swing CHoCH)
    swing_pos = False       # current position entered via swing CHoCH (swing-only mgmt)
    # MANUAL-position takeover (user's own buys): ratcheting protective low from
    # SWING bull structure (BOS/CHoCH rmin). Used only when the broker holds the
    # stock but the strategy replay is FLAT (= a position the strategy didn't open).
    manage_manual = bool(cfg.p("manage_manual_positions", True))
    swing_stop = 0.0
    closes = []
    has_long = False
    timeline = []
    last_intents = []
    last = len(bars) - 1
    for i, (o, h, l, c) in enumerate(bars):
        closes.append(c)
        if prev_c is not None:                            # roll ATR every bar
            tr = max(h - l, abs(h - prev_c), abs(l - prev_c))
            if len(tr_seed) < atr_p:
                tr_seed.append(tr)
                if len(tr_seed) == atr_p:
                    atr_val = sum(tr_seed) / atr_p
            else:
                atr_val = (atr_val * (atr_p - 1) + tr) / atr_p
        prev_c = c
        rt = _coerce_bartime(times[i]) if i < len(times) else i
        if i < warmup_n:
            eng.warmup_bar(o, h, l, c, i)
            if ieng is not None:
                ieng.warmup_bar(o, h, l, c, i)
            if i == warmup_n - 1:
                eng.finish_warmup()
                if ieng is not None:
                    ieng.finish_warmup()
                prev_swt = eng.sw_choch_time     # baseline: only NEW swing CHoCH trigger
            continue
        cur_day = _date_of(rt)
        # A-share T+1: a position opened today cannot be sold today. A full close
        # signalled on the entry day was deferred -> execute it now at the NEXT
        # trading day's OPEN (pre-market auction proxy).
        if has_long and pending is not None and cur_day != entry_day:
            ci = dict(pending); ci["bar_index"] = i; ci["time"] = rt
            ci["price"] = o; ci["sl"] = strat.L_sl; ci["t1_deferred"] = True
            ci["qty_ratio"] = pos_qr if pos_qr > 0 else None   # full close -> remaining size
            timeline.append(ci)
            if i == last:
                last_intents.append(ci)
            has_long = False; pending = None; entry_day = None; pos_qr = 0.0
            swing_pos = False; pos_owner = None
        evs = eng.update(o, h, l, c, i)
        ievs = ieng.update(o, h, l, c, i) if ieng is not None else []
        # ratchet the swing protective low up on every bull swing structure (for the
        # manual-position trailing stop). Monotonic up = a trailing stop.
        for _ev in eng._swing_events:
            if _ev.kind in (EV_BULL_BOS, EV_BULL_CHOCH) and _ev.rmin > swing_stop:
                swing_stop = _ev.rmin
        bar_intents = strat.process(evs, i, c, closes, has_long)
        ex = strat.check_trend_line_stop(i, c, has_long)
        if ex is not None:
            bar_intents.append(ex)
        # price-level stops: only while a position carried INTO this bar and
        # the strategy itself did not enter/exit on this same bar.
        opened = any(it.get("act") == "enter" for it in bar_intents)
        closed = any(it.get("act") == "close" for it in bar_intents)
        # swing-entered positions managed SWING-only: drop internal stop-moves /
        # closes, and (below) re-derive from swing BOS / swing bear CHoCH.
        if has_long and swing_pos and swing_only_stop:
            bar_intents = [it for it in bar_intents if it.get("act") != "move_stop"]
        if has_long and swing_pos and swing_only_exit:
            bar_intents = [it for it in bar_intents if it.get("act") != "close"]
            closed = False
        # ICT-owned positions are managed by ICT structure ONLY: drop the SMC
        # structural management (move_stop from new BOS, rev_choch/rev_bos closes,
        # internal trend-line stop) and re-derive from ICT events below. The
        # generic price-level stops (auto_sl / ATR / MA) still apply.
        if has_long and pos_owner == "ict":
            bar_intents = [it for it in bar_intents
                           if it.get("act") not in ("move_stop", "close")]
            closed = False
            for iev in ievs:
                if iev.kind in (ICT_BULL_MSS, ICT_BULL_BOS):
                    new_sl = ieng.last_swing_low()      # trail up to the most recent higher-low
                    if new_sl is None:
                        new_sl = iev.mss_lo
                    _ob = ieng.unbroken_bull_ob_overlapping(c)
                    if _ob is not None and _ob.btm > new_sl:
                        new_sl = _ob.btm
                    if strat.L_sl < new_sl < c:         # only raise, keep below price
                        prev_sl = strat.L_sl
                        strat.L_sl = new_sl
                        bar_intents.append({"act": "move_stop", "symbol": symbol,
                                            "prev_sl": prev_sl, "sl": strat.L_sl,
                                            "tp": strat.L_tp, "price": c})
            _bm = ieng.fresh_bear_mss()
            if _bm is not None:                          # exit: bear MSS + bear OB or price<20MA
                _mah = (sum(closes[-ict_ma_h:]) / ict_ma_h) if len(closes) >= ict_ma_h else 0.0
                if (ieng.unbroken_bear_ob_overlapping(c) is not None
                        or (_mah > 0 and c < _mah)):
                    bar_intents.append({"act": "close", "symbol": symbol,
                                        "reason": "ict_bear_exit", "price": c,
                                        "sl": strat.L_sl})
        # HARD structural stop-loss ALWAYS protects, including swing-entry positions:
        # the entry's stop price is a real floor (the swing low / OB bottom that the
        # setup is invalidated below). Previously swing_only_exit positions skipped
        # ALL price-level stops and could ride far below their stop, only exiting on a
        # swing bear CHoCH (xu139 #2). Now the protective stop fires regardless; the
        # OTHER price management (ATR trail / fixed TP / MA stop) stays swing-gated.
        if (has_long and not opened and not closed and auto_sl
                and strat.L_sl > 0 and l <= strat.L_sl):
            bar_intents.append({"act": "close", "symbol": symbol,
                                "reason": "sl_hit", "price": strat.L_sl, "sl": strat.L_sl})
            closed = True                                 # block other exits this bar
        # ATR trail / fixed TP / MA stop: skipped for swing-only-exit positions (they
        # ride the trend) and once the hard stop already fired this bar.
        if has_long and not opened and not closed and not (swing_pos and swing_only_exit):
            if enable_atr and atr_val > 0:
                lvl = c - m_atr * atr_val
                if lvl > atr_lvl:                         # stop only ratchets up
                    atr_lvl = lvl
                # profit-only trailing stop: the ATR stop line must have ratcheted
                # ABOVE the entry price (so closing locks in a gain). When under
                # water the downside is left to the structural / trend-line stop.
                if (not atr_done and atr_lvl > 0 and entry_px > 0
                        and atr_lvl > entry_px and l <= atr_lvl
                        and cur_day != entry_day):     # T+1: no same-day sell
                    bar_intents.append({"act": "close", "symbol": symbol,
                                        "reason": "atr_stop", "price": atr_lvl, "sl": atr_lvl,
                                        "partial": True, "qty_ratio": atr_close_ratio})
                    atr_done = True
            if auto_tp and strat.L_tp > 0 and h >= strat.L_tp:
                bar_intents.append({"act": "close", "symbol": symbol,
                                    "reason": "tp_hit", "price": strat.L_tp, "sl": strat.L_sl})
            elif ma_stop_on and len(closes) >= ma_slow:        # MA stop: fast<slow -> close
                maf = sum(closes[-ma_fast:]) / ma_fast
                mas = sum(closes[-ma_slow:]) / ma_slow
                if maf < mas:
                    bar_intents.append({"act": "close", "symbol": symbol,
                                        "reason": "ma_stop", "price": c, "sl": c})
        # swing-only management for swing-entered positions: swing BULL BOS moves
        # the stop (adjust); swing BEAR CHoCH exits the position. Skipped if the hard
        # stop already closed it this bar.
        if has_long and swing_pos and not closed:
            for ev in eng._swing_events:
                if swing_only_stop and ev.kind == EV_BULL_BOS:
                    strat.L_tp = ev.level + (ev.level - strat.L_prev_bos_min)
                    if ev.rmin > strat.L_sl:           # emit ONLY when the stop rises
                        prev_sl = strat.L_sl
                        strat.L_sl = ev.rmin
                        bar_intents.append({"act": "move_stop", "symbol": symbol,
                                            "prev_sl": prev_sl, "sl": strat.L_sl,
                                            "tp": strat.L_tp, "price": c})
                    strat.L_prev_bos_min = ev.rmin
                elif swing_only_exit and ev.kind == EV_BEAR_CHOCH:
                    bar_intents.append({"act": "close", "symbol": symbol,
                                        "reason": "swing_exit", "price": c, "sl": strat.L_sl})
        # ICT price-action entry (INDEPENDENT computation; ICT has priority on a
        # same-bar tie because it fires more often). Only while flat. A = unbroken
        # bull OB overlapping price + fresh bull MSS; B = standalone fresh bull MSS
        # near the 20MA (no overlapping OB). Still passes the downstream gates
        # (D1/market/ATR/M15) via analyze_symbol; a blocked entry leaves a trace.
        if ict_on and ieng is not None and not has_long:
            _iev = ieng.fresh_bull_mss()
            _ictin = None
            if _iev is not None:
                _ob = ieng.unbroken_bull_ob_overlapping(c)
                if _ob is not None:                                  # condition A
                    _sl = _ob.btm
                    _ictin = ("ict_ob_mss", _sl, _iev.mss_hi, _ob.btm)
                else:                                                # condition B
                    _mah = (sum(closes[-ict_ma_h:]) / ict_ma_h
                            if len(closes) >= ict_ma_h else 0.0)
                    _d1ok = True if d1_ma20 is None else bool(d1_ma20.get(cur_day, True))
                    if (_mah > 0 and atr_val > 0 and c > _mah and _d1ok
                            and abs(_iev.level - _mah) <= atr_val):
                        _ictin = ("ict_ma_mss", _iev.mss_lo, _iev.mss_hi, _iev.mss_lo)
            else:                                                    # condition C: OB then BOS
                _bos = ieng.bull_bos()                               # continuation break-of-structure
                if _bos is not None:
                    _ob = ieng.recent_unbroken_bull_ob(c)           # a still-respected demand OB
                    if _ob is not None:
                        _ictin = ("ict_ob_bos", _ob.btm, _bos.mss_hi, _ob.btm)
            if _ictin is not None:
                _rsn, _sl, _mhi, _mlo = _ictin
                if _sl > 0 and c > _sl:
                    _tp = _mhi + (_mhi - _sl)
                    # ICT priority: drop any SMC enter produced on this same bar
                    bar_intents = [it for it in bar_intents if it.get("act") != "enter"]
                    strat.L_active = True; strat.L_sl = _sl; strat.L_tp = _tp
                    strat.L_prev_bos_min = _sl; strat.L_add_count = 0
                    strat.L_pyr_fraction = 1.0; strat.L_await_first_bos = False
                    _po, _pc = (bars[i - 1][0], bars[i - 1][3]) if i > 0 else (o, c)
                    bar_intents.append({"act": "enter", "symbol": symbol, "entry": c,
                                        "sl": _sl, "tp": _tp, "reason": _rsn,
                                        "case": "ict", "price": c, "owner": "ict",
                                        "suspect": _is_suspect_bar(o, h, l, c, _po, _pc),
                                        "mss_hi": _mhi, "mss_lo": _mlo,
                                        "mss_mid": (_mhi + _mlo) / 2.0})
                    opened = True
        # large-cycle entry: a FRESH swing bull CHoCH while flat = first-BOS buy.
        # Subject to the same downstream gates (D1/market/MA) via analyze_symbol +
        # Web greying, as it is reported as a normal "entry" intent.
        if (swing_entry and not has_long and not opened
                and eng.sw_choch_dir == 1 and eng.sw_choch_time is not None
                and eng.sw_choch_time != prev_swt):
            s_sl = eng.sw_choch_rmin
            if s_sl > 0 and c > s_sl:
                s_tp = eng.sw_choch_level + (eng.sw_choch_level - eng.sw_choch_rmin)
                strat.L_active = True; strat.L_sl = s_sl; strat.L_tp = s_tp
                strat.L_prev_bos_min = s_sl; strat.L_add_count = 0; strat.L_pyr_fraction = 1.0
                strat.L_await_first_bos = False
                bar_intents.append({"act": "enter", "symbol": symbol, "entry": c, "sl": s_sl,
                                    "tp": s_tp, "reason": "swing_choch", "case": "swing", "price": c})
        prev_swt = eng.sw_choch_time
        for it in bar_intents:
            it = dict(it); it["bar_index"] = i; it["time"] = rt
            act = it.get("act")
            if act == "enter":
                has_long = True
                atr_done = False; atr_lvl = 0.0           # reset ATR stop per position
                entry_px = it.get("entry") or it.get("price") or c
                entry_day = cur_day
                pos_qr = _per_stock_alloc_ratio(cfg, entry_px, it.get("sl"), pe)  # capital/risk sized
                atr_close_ratio = pos_qr * tr_ratio       # ATR partial = fraction of THIS position
                swing_pos = (it.get("reason") == "swing_choch")   # swing-only mgmt if swing entry
                # which logic owns this position -> drives management on later bars
                pos_owner = it.get("owner") or (
                    "ict" if str(it.get("reason", "")).startswith("ict_") else "smc")
                # Decision #8: tag SMC entries with suspect-candle metadata too (the
                # ICT branch already set these). mss_hi/mss_lo approximate the swing
                # range so the executor can compute a mid-range pullback limit.
                if "suspect" not in it:
                    _pj = bars[i - 1] if i > 0 else (o, h, l, c)
                    it["suspect"] = _is_suspect_bar(o, h, l, c, _pj[0], _pj[3])
                    _shi = max(h, float(it.get("entry") or c))
                    _slo = float(it.get("sl") or l)
                    it["mss_hi"] = _shi; it["mss_lo"] = _slo
                    it["mss_mid"] = (_shi + _slo) / 2.0
                # 220 tiered-entry metadata. The nearest 1H bull FVG below the entry
                # and the 1H MA50 are only computable HERE (ieng/closes live in this
                # replay); tag them on the intent. analyze_symbol then adds the DAILY FVG
                # and the 5-day / 52-week high flags (it has the daily bars) and decides
                # the final plan kind (dfvg/hfvg/ma50/manual_confirm). This supersedes the
                # 215 single-tier fvg_new_high_pullback (folded into the 5-day tiering).
                _epx = float(it.get("entry") or c)
                it["entry_px"] = round(_epx, 3)
                if ieng is not None:
                    _hf = _nearest_bull_fvg_below(ieng, _epx)
                    if _hf is not None:
                        it["hfvg_top"] = round(_hf[0], 3)
                        it["hfvg_btm"] = round(_hf[1], 3)
                if len(closes) >= 50:
                    it["ma50"] = round(sum(closes[-50:]) / 50.0, 3)
                if (gate_ma_on and len(closes) >= ma_slow      # MA gate: entry blocked if fast<slow
                        and sum(closes[-ma_fast:]) / ma_fast
                            < sum(closes[-ma_slow:]) / ma_slow):
                    it["ma_blocked"] = True
                # confluence (pre-market 2% premium-cap bypass): count INDEPENDENT
                # same-bar bullish triggers. ICT MSS/BOS = 1; ICT OB stacked with that
                # = +1 ("OB + MSS/BOS"); a same-bar SMC swing bull CHoCH/BOS = +1; a
                # same-bar SMC internal bull CHoCH/BOS = +1. >=2 -> multi-confluence.
                if "confluence" not in it:
                    _cf = 0
                    if ieng is not None:
                        _im = ieng.fresh_bull_mss() is not None
                        _ib = ieng.bull_bos() is not None
                        _io = (ieng.unbroken_bull_ob_overlapping(c) is not None
                               or ieng.recent_unbroken_bull_ob(c) is not None)
                        if _im or _ib:
                            _cf += 1
                        if _io and (_im or _ib):
                            _cf += 1
                    if any(ev.kind in (EV_BULL_CHOCH, EV_BULL_BOS)
                           for ev in eng._swing_events):
                        _cf += 1
                    if any(ev.kind in (EV_BULL_CHOCH, EV_BULL_BOS) for ev in evs):
                        _cf += 1
                    it["confluence"] = _cf >= 2
            elif act == "add":
                add_base = _per_stock_alloc_ratio(cfg, it.get("price") or c, it.get("sl"), pe)
                pos_qr += add_base * float(it.get("fraction", 1.0))
            elif act == "close" and it.get("partial"):
                pos_qr = max(0.0, pos_qr - float(it.get("qty_ratio", 0) or 0))  # partial close
            elif act == "close":
                if entry_day is not None and cur_day == entry_day:
                    # T+1: same-day full close -> defer to next trading day's open
                    if pending is None:
                        pending = {"act": "close", "symbol": symbol,
                                   "reason": it.get("reason")}
                    continue   # do not emit now; keep has_long until deferred flush
                it["qty_ratio"] = pos_qr if pos_qr > 0 else None   # full close -> remaining size
                has_long = False; pos_qr = 0.0; swing_pos = False; pos_owner = None
            timeline.append(it)
            if i == last:
                last_intents.append(it)
    # ---- MANUAL-position takeover (user's OWN buys) --------------------------
    # Reached only when the broker HOLDS this stock (broker_cost>0) yet the strategy
    # replay ended FLAT (has_long False) -> a position the strategy never opened.
    # Per user rule (2026-06-24):
    #   * latest swing CHoCH is BULL (sw_choch_dir==1) -> manage swing-only: exit
    #     ONLY on a fresh swing BEAR CHoCH (swing-sell). No price/BOS stop.
    #   * otherwise -> trail a PROFIT-ONLY stop at the most recent swing bull BOS low
    #     (swing_stop). Engage only if that stop is ABOVE the real cost (so it locks a
    #     gain); when price breaks below it -> exit. The stop auto-ratchets up via the
    #     per-bar swing_stop tracking above.
    #   * a fresh swing BEAR CHoCH (swing-exit) ALWAYS closes, regardless of profit.
    # Never sets a loss-locking stop; an underwater manual position is held until a
    # swing signal or a profitable BOS break. Sized off the REAL holding downstream.
    if (manage_manual or owned) and broker_cost > 0 and not has_long and last >= warmup_n:
        o_l, h_l, l_l, c_l = bars[last]
        rt_l = _coerce_bartime(times[last]) if last < len(times) else last
        fresh_bear = any(ev.kind == EV_BEAR_CHOCH for ev in eng._swing_events)
        mci = None
        # Effective real-stop authorization:
        #   * owned (strategy round active for this stock) -> ALWAYS on. A strategy
        #     trade auto-stops per pool/risk settings with NO manual authorization,
        #     even if the bounded replay ended flat (e.g. original entry off-window or
        #     a manual re-buy). reason 'system_auto_stop'.
        #   * else per-stock pool flag takeover_stop (default OFF) -> the user's opt-in
        #     for a genuinely MANUAL position; default OFF keeps the profit-only rule
        #     (only stop when swing_stop locks a gain above cost; an underwater manual
        #     position is held until a swing signal). reason 'manual_takeover_stop'.
        manual_takeover = bool(pe.get("takeover_stop", False)) if pe else False
        takeover = bool(owned) or manual_takeover
        if fresh_bear:                                    # swing-exit (sell signal) -> always close
            mci = {"act": "close", "symbol": symbol, "reason": "swing_exit",
                   "price": c_l, "sl": swing_stop}
        elif (swing_stop > 0 and l_l <= swing_stop
              and (takeover or (eng.sw_choch_dir != 1 and swing_stop > broker_cost))):
            _uw = swing_stop <= broker_cost               # stop is below cost -> a loss
            _reason = "manual_bos_stop"                   # profit-locking stop (above cost)
            if takeover and _uw:
                _reason = "system_auto_stop" if owned else "manual_takeover_stop"
            mci = {"act": "close", "symbol": symbol, "reason": _reason,
                   "price": swing_stop, "sl": swing_stop}      # break below swing low -> exit
        if mci is not None:
            mci["bar_index"] = last; mci["time"] = rt_l
            mci["qty_ratio"] = None                        # full close (size off broker)
            mci["manual"] = True
            timeline.append(mci)
            last_intents.append(mci)
        # allow-add: when "allow add" (per-stock auto_add) is on for this manually-
        # held stock and a FRESH bull swing BOS prints (not exiting), pyramid it.
        # Flows through exits -> gates -> execute_signals 'add' branch (gated).
        elif (pe and pe.get("auto_add")
              and any(ev.kind == EV_BULL_BOS for ev in eng._swing_events)):
            aci = {"act": "add", "symbol": symbol, "entry": c_l, "price": c_l,
                   "sl": swing_stop, "reason": "manual_add", "manual": True,
                   "fraction": 1.0, "bar_index": last, "time": rt_l}
            timeline.append(aci)
            last_intents.append(aci)
    # ---- surface a LAST-BAR would-be entry filtered by EMA/trend/RR ----------
    # A bull BOS that triggered _try_enter_long but was rejected leaves no enter
    # intent -> invisible. For a NON-held new-entry candidate, emit an 'enter_block'
    # on the last bar ONLY (not into the timeline) so analyze_symbol can surface the
    # reason in the trade record. Never executed (not an entry/exit). Holdings are
    # skipped (broker_cost>0) -> no spurious "not-bought" on positions you own.
    if (broker_cost <= 0 and not has_long and strat.last_reject is not None
            and strat.last_reject[0] == last
            and not any(it.get("act") == "enter" and it.get("bar_index") == last
                        for it in last_intents)):
        last_intents.append({"act": "enter_block", "symbol": symbol,
                             "reason": strat.last_reject[1], "price": bars[last][3],
                             "bar_index": last})
    # has_long = strategy's FINAL position state. With the broker holding this stock,
    # has_long True => the STRATEGY opened/holds it (system-managed, full auto stop
    # management); False => the broker holds it but the strategy is flat = a MANUAL
    # (user's own) buy -> the manual-takeover rule / takeover_stop applies.
    return timeline, last_intents, has_long


def _date_of(t):
    """YYYYMMDD int from a coerced bar time (handles 8/12/14-digit forms)."""
    try:
        s = str(int(t))
    except Exception:
        return 0
    return int(s[:8]) if len(s) >= 8 else int(s or 0)


def _fmt_bt(t):
    """Readable 'YYYY-MM-DD HH:MM' from a bar time (14-digit YYYYMMDDhhmmss or
    epoch-ms). For debug dumps so swing points line up with TradingView."""
    try:
        v = int(t)
    except Exception:
        return str(t)
    s = str(v)
    if len(s) == 14:
        return "%s-%s-%s %s:%s" % (s[0:4], s[4:6], s[6:8], s[8:10], s[10:12])
    if len(s) == 8:
        return "%s-%s-%s" % (s[0:4], s[4:6], s[6:8])
    try:
        return time.strftime("%Y-%m-%d %H:%M", time.localtime(v / 1000.0))
    except Exception:
        return s


def _backtest_rounds(sigs):
    """Pure: turn a windowed list of _intent_signal items into (rows, summary) for the
    single-stock backtest. Virtual long position on a fixed 100-share notional; entry/add
    push, close/stop/take_profit pop (fraction=qty_ratio for ATR partials else full).
    round_pnl is attached to close-family rows; a round finalizes when qty returns to 0.
    No account state -> account-agnostic (any client can compute any symbol)."""
    NOTIONAL = 100
    qty = 0.0; cost_qty = 0.0; invested = 0.0; realized = 0.0
    rounds = []          # (return_pct, realized)
    rows = []
    for s in sigs:
        act = s.get("action")
        try:
            px = float(s.get("entry") or 0.0)
        except Exception:
            px = 0.0
        row = {"action": act, "reason": s.get("reason", "") or "",
               "bar_time": int(s.get("bar_time", 0) or 0),
               "price": px, "sl": s.get("sl"),
               "qty": 0, "fraction": None, "round_pnl": None}
        if act in ("entry", "add"):
            if act == "entry" and qty <= 0:
                qty = 0.0; cost_qty = 0.0; invested = 0.0; realized = 0.0
            cost_qty += px * NOTIONAL; qty += NOTIONAL; invested += px * NOTIONAL
            row["qty"] = NOTIONAL
        elif act in ("close", "stop_loss", "take_profit"):
            if qty > 0:
                fr = s.get("qty_ratio")
                try:
                    fr = float(fr) if fr is not None else 1.0
                except Exception:
                    fr = 1.0
                if fr <= 0 or fr > 1:
                    fr = 1.0
                cqty = int(round(qty * fr)) or int(qty)
                if cqty > qty:
                    cqty = int(qty)
                avg = cost_qty / qty if qty > 0 else 0.0
                pnl = (px - avg) * cqty
                realized += pnl
                row["qty"] = cqty; row["fraction"] = round(fr, 6); row["round_pnl"] = round(pnl, 3)
                cost_qty -= avg * cqty; qty -= cqty
                if qty <= 0:
                    ret = (realized / invested * 100.0) if invested > 0 else 0.0
                    rounds.append((ret, realized))
                    qty = 0.0; cost_qty = 0.0; invested = 0.0; realized = 0.0
        rows.append(row)
    n = len(rounds)
    wins = sum(1 for r in rounds if r[1] > 0)
    tot_ret = sum(r[0] for r in rounds)
    summary = {"round_trips": n, "wins": wins,
               "win_rate": round(100.0 * wins / n, 2) if n else 0.0,
               "realized_pnl": round(sum(r[1] for r in rounds), 2),
               "total_return_pct": round(tot_ret, 2),
               "avg_return_pct": round(tot_ret / n, 2) if n else 0.0}
    return rows, summary


def extract_d1_states(cfg, bars, times):
    """Daily SWING state timeline. Bull state = the last D1 swing event was a
    bull CHoCH/BOS (engine.trend==1); bear state otherwise. Returns
      (changes, current_bull)
    changes = [{time, date, state:'bull'/'bear'}] at each state flip (incl.
    warmup-era, tracked via engine.trend which updates every bar). Used to
    validate 1H signals: only 1H entries while D1 is bull are real buys."""
    sl = int(cfg.p("swing_length", 50)); il = int(cfg.p("internal_length", 5))
    fc = bool(cfg.p("filter_conf", False))
    eng = SMCEngine(length=sl, internal_length=il, high_precision=True, filter_conf=fc)
    warmup_n = max(sl * 2, 60)
    changes = []
    last = 0
    for i, (o, h, l, c) in enumerate(bars):
        if i < warmup_n:
            eng.warmup_bar(o, h, l, c, i)
            if i == warmup_n - 1:
                eng.finish_warmup()
        else:
            eng.update(o, h, l, c, i)
        tr = eng.itrend                     # INTERNAL trend = last internal CHoCH/BOS dir
        if tr != 0 and tr != last:          # (matches the daily CHoCH the chart shows;
            last = tr                       #  swing/length=50 is far too coarse -> ~1 flip/yr)
            rt = _coerce_bartime(times[i]) if i < len(times) else i
            changes.append({"time": rt, "date": _date_of(rt), "price": c,
                            "state": "bull" if tr == 1 else "bear"})
    return changes, (eng.itrend == 1)


def _state_at(changes, t):
    """State string in effect at time t (last flip on/before t's date), or None.
    Works for D1 bull/bear changes and 60m buyable/wait changes."""
    d = _date_of(t)
    st = None
    for ch in changes:
        if ch["date"] <= d:
            st = ch["state"]
        else:
            break
    return st


# =====================================================================
# 5. RESONANCE  (3 gates; missing sector -> skip gate1/2)
# =====================================================================
class ResonanceParams:
    def __init__(self, p):
        self.enabled = bool(p.get("resonance_enabled", True))
        self.ema_fast = int(p.get("ema_fast", 21))
        self.ema_mid = int(p.get("ema_mid", 55))
        self.peer_min = int(p.get("res_peer_min", 2))


def resonance_check(rp, sector_closes, sector_bull, sector_available,
                    peer_bull_count, market_closes):
    if not rp.enabled:
        return True, "resonance off"
    gates = {}
    if sector_available:
        gates["sector_dir"] = ema_bull_rising(sector_closes, rp.ema_fast, rp.ema_mid)
        gates["sector_struct"] = bool(sector_bull)
    gates["peer"] = peer_bull_count >= rp.peer_min
    gates["market"] = ema_bull_rising(market_closes, rp.ema_fast, rp.ema_mid)
    failed = [k for k, v in gates.items() if not v]
    return (len(failed) == 0), ("pass" if not failed else "fail:" + ",".join(failed))


# =====================================================================
# 6. STRATEGY PARAMS holder + server config
# =====================================================================
class Config:
    """Mirror of server ConfigDto + strategy_params."""

    def __init__(self):
        self.running = False
        self.authorized = False
        self.config_version = -1
        self.capital_limit = 0.0
        self.no_order_after = "14:55"
        self.offline_policy = "keep_until_close"
        self.stock_pool = []          # list of dict PoolEntry
        self.owned_symbols = []       # server-pushed active-round symbols (auto-stop owned)
        self.params = {}              # strategy_params dict

    def load_from_dto(self, dto):
        if not dto:
            return
        self.running = bool(dto.get("running", False))
        self.authorized = bool(dto.get("authorized", False))
        self.config_version = int(dto.get("config_version", -1))
        self.capital_limit = float(dto.get("capital_limit", 0) or 0)
        self.no_order_after = dto.get("no_order_after", "14:55") or "14:55"
        self.offline_policy = dto.get("offline_policy", "keep_until_close")
        self.stock_pool = dto.get("stock_pool", []) or []
        # server-pushed owned set (stocks with an active strategy round, incl. backfilled
        # legacy holdings). Stored so _is_owned can consult it even before any local order
        # this session -> those positions get default auto stop-loss. Driver merges it.
        self.owned_symbols = [c for c in (dto.get("owned_symbols", []) or []) if c]
        sp = dto.get("strategy_params", {})
        if isinstance(sp, dict):
            self.params = sp

    # convenient param getters with defaults (align DefaultClientConfig.cs)
    def p(self, key, default):
        v = self.params.get(key, default)
        return v if v is not None else default

    def pool_symbols(self):
        return [e.get("symbol") for e in self.stock_pool if e.get("symbol")]

    def pool_entry(self, symbol):
        for e in self.stock_pool:
            if e.get("symbol") == symbol:
                return e
        return None


# =====================================================================
# 7. JUNZHI API adapters (market data / sector / name / account / order)
#    global funcs (passorder, get_trade_detail_data, get_industry_name_of_stock)
#    are looked up defensively to avoid NameError on environments lacking them.
# =====================================================================
def _g(name):
    return globals().get(name)


def _acct():
    """Account id for queries/orders: virtual backtest account in BACKTEST,
    else the real broker account."""
    return BACKTEST_ACCID if BACKTEST else JUNZHI_ACCID


def _acct_ty():
    """Account type string: backtest uses cash STOCK; live uses configured type."""
    return "STOCK" if BACKTEST else _ACCT_TYPE


def _margin_eligible(ctx, code):
    """Whether `code` is a financing (rongzi) target so a financed buy (opType 27)
    is allowed. QMT-specific -- refine/calibrate on the real terminal. Defensive:
    try get_instrument_detail flags; if undetermined return True (attempt financing,
    broker rejects non-targets). This is the single hook to tighten later (e.g.
    rank by margin ratio / conversion rate, or restrict to a configured target set)."""
    try:
        det = _g("get_instrument_detail")
        if det is not None:
            d = det(code)
            if isinstance(d, dict):
                for k in ("bIsMarginTradable", "IsMarginTradable", "isMarginTradable",
                          "bFinanceable", "financeable"):
                    if k in d:
                        return bool(d[k])
    except Exception:
        pass
    return True


def md_ex(ctx, fields, codes, period, count, end=None):
    """Return dict{code: {'open':[],'high':[],'low':[],'close':[],'volume':[],'time':[]}}.
    In BACKTEST, pass end_time=<current replay bar> + subscribe=False so JunZhi returns
    bars UP TO that bar (windowed historical), not the latest live data. `end`
    (YYYYMMDDHHMMSS) forces the same windowed read REGARDLESS of BACKTEST -> used by the
    on-demand single-stock backtest running in a LIVE client."""
    out = {}
    win = end or (_BT_END[0] if BACKTEST else None)
    try:
        if win:
            d = ctx.get_market_data_ex(fields, codes, period=period, count=count,
                                       dividend_type=DIVIDEND_TYPE,
                                       end_time=win, subscribe=False)
        else:
            d = ctx.get_market_data_ex(fields, codes, period=period, count=count,
                                       dividend_type=DIVIDEND_TYPE)
    except Exception as e:
        _log("md_ex FAIL %s" % period, repr(e))
        return out
    if not isinstance(d, dict):
        return out
    for code, df in d.items():
        rec = {}
        if df is None:
            out[code] = rec
            continue
        try:
            for col in fields:
                try:
                    rec[col] = [float(x) for x in df[col].tolist()]
                except Exception:
                    rec[col] = []
            try:
                rec["time"] = list(df.index)
            except Exception:
                rec["time"] = []
        except Exception:
            pass
        out[code] = rec
    return out


def _ensure_history(ctx, codes, period, days):
    """Best-effort: pull historical bars into JunZhi's local store so
    get_market_data_ex returns deep history. In live/simulation mode only
    recent bars are cached (1m ~240 but 1d/1h nearly empty); a proper
    backtest with a long date range avoids this. No-op if the download API
    is unavailable or blocked by the sandbox."""
    f = getattr(ctx, "download_history_data", None) or _g("download_history_data")
    if f is None or not codes:
        return False
    end = time.strftime("%Y%m%d")
    days = min(int(days), DATA_MAX_BACKDAYS)              # cap to data-permission window
    start = time.strftime("%Y%m%d", time.localtime(time.time() - days * 86400))
    ok = 0
    for code in codes:
        try:
            f(code, period, start, end)
            ok += 1
        except Exception as e:
            _log("download_history_data FAIL %s %s" % (code, period), repr(e))
            return False
    _log("download_history_data", "%s x%d %s..%s" % (period, ok, start, end))
    return True


def _period_ready(ctx, codes, period, need):
    """Non-blocking readiness check: do the (sampled) codes have >= `need` bars
    for `period`? With full local history the resample is ready immediately, so
    we never block/sleep. Samples up to 3 codes (cheap) to decide. Returns the
    min bar-count seen (>=need means ready)."""
    sample = [c for c in codes if c][:3]
    if not sample:
        return need
    try:
        d = ctx.get_market_data_ex(["close"], sample, period=period, count=need + 5)
    except Exception:
        return 0
    if not isinstance(d, dict):
        return 0
    lo = need + 5
    for code in sample:
        df = d.get(code)
        n = 0
        try:
            n = len(df["close"].tolist()) if df is not None else 0
        except Exception:
            n = 0
        if n < lo:
            lo = n
    return lo


def ohlc_bars(rec):
    """Build list of (o,h,l,c) from a md_ex record; aligned + finite only."""
    o = rec.get("open", []); h = rec.get("high", [])
    l = rec.get("low", []); c = rec.get("close", [])
    n = min(len(o), len(h), len(l), len(c))
    bars = []
    for i in range(n):
        if o[i] > 0 and h[i] > 0 and l[i] > 0 and c[i] > 0:
            bars.append((o[i], h[i], l[i], c[i]))
    return bars


def ohlc_bars_t(rec):
    """Like ohlc_bars but also returns each kept bar's ms-epoch time (aligned to
    the bars list). Used by the daily-T history backtest to stamp records."""
    o = rec.get("open", []); h = rec.get("high", [])
    l = rec.get("low", []); c = rec.get("close", []); t = rec.get("time", [])
    n = min(len(o), len(h), len(l), len(c))
    bars = []; times = []
    for i in range(n):
        if o[i] > 0 and h[i] > 0 and l[i] > 0 and c[i] > 0:
            bars.append((o[i], h[i], l[i], c[i]))
            times.append(_bar_ms(t[i]) if i < len(t) else 0)
    return bars, times


def build_bars_payload(code, period, rec, name="", req_id="", max_zones=18):
    """Build JSON-serializable OHLCV + ICT OB/FVG payload from a md_ex record."""
    o = rec.get("open", []) or []
    h = rec.get("high", []) or []
    l = rec.get("low", []) or []
    c = rec.get("close", []) or []
    v = rec.get("volume", []) or []
    t = rec.get("time", []) or []
    n = min(len(o), len(h), len(l), len(c))
    bars = []
    ict = ICTEngine()
    for i in range(n):
        try:
            ov = float(o[i]); hv = float(h[i]); lv = float(l[i]); cv = float(c[i])
            vv = float(v[i]) if i < len(v) and v[i] is not None else 0.0
            ts = _bar_ms(t[i]) if i < len(t) else 0
        except Exception:
            continue
        if not (ov > 0 and hv > 0 and lv > 0 and cv > 0 and ts > 0):
            continue
        if not (math.isfinite(ov) and math.isfinite(hv) and math.isfinite(lv) and math.isfinite(cv)):
            continue
        bars.append({
            "timestamp": int(ts),
            "open": round(ov, 4),
            "high": round(hv, 4),
            "low": round(lv, 4),
            "close": round(cv, 4),
            "volume": round(max(0.0, vv if math.isfinite(vv) else 0.0), 2),
        })
        try:
            ict.update(ov, hv, lv, cv, int(ts), vol=vv)
        except Exception:
            pass

    last_ts = bars[-1]["timestamp"] if bars else 0
    first_ts = bars[0]["timestamp"] if bars else 0
    obs = []
    for bull, arr in ((True, getattr(ict, "bull_obs", [])), (False, getattr(ict, "bear_obs", []))):
        for ob in (arr or [])[:max_zones]:
            try:
                st = int(ob.loc) if ob.loc else first_ts
                et = int(ob.break_loc) if (getattr(ob, "breaker", False) and ob.break_loc) else last_ts
                obs.append({
                    "type": "ob",
                    "bull": bull,
                    "top": round(float(ob.top), 4),
                    "bottom": round(float(ob.btm), 4),
                    "start_ts": st,
                    "end_ts": et if et >= st else last_ts,
                    "active": not bool(getattr(ob, "breaker", False)),
                    "breaker": bool(getattr(ob, "breaker", False)),
                    "vol_ratio": round(float(getattr(ob, "vol_ratio", 0.0)), 3),
                    "strength": round(float(getattr(ob, "ob_strength", 0.0)), 2),
                })
            except Exception:
                continue

    fvgs = []
    for bull, arr in ((True, getattr(ict, "bull_fvgs", [])), (False, getattr(ict, "bear_fvgs", []))):
        for fg in (arr or [])[:max_zones]:
            try:
                st = int(fg.loc) if fg.loc else first_ts
                fvgs.append({
                    "type": "fvg",
                    "bull": bull,
                    "top": round(float(fg.top), 4),
                    "bottom": round(float(fg.btm), 4),
                    "start_ts": st,
                    "end_ts": last_ts,
                    "active": bool(getattr(fg, "active", True)),
                    "breaker": False,
                })
            except Exception:
                continue

    liq_pools = []
    for lp in (getattr(ict, "liq_pools", []) or [])[:max_zones]:
        try:
            st = int(lp.start_t) if lp.start_t else first_ts
            et = int(lp.sweep_t) if (lp.swept and lp.sweep_t) else (int(lp.end_t) if lp.end_t else last_ts)
            liq_pools.append({
                "bull": bool(lp.bull),
                "level": round(float(lp.level), 4),
                "start_ts": st,
                "end_ts": et if et >= st else last_ts,
                "touches": int(lp.touches),
                "swept": bool(lp.swept),
                "sweep_ts": int(lp.sweep_t) if lp.sweep_t else None,
            })
        except Exception:
            continue

    return {
        "req_id": str(req_id or ""),
        "symbol": str(code or ""),
        "name": str(name or ""),
        "period": str(period or "60m"),
        "bars": bars,
        "obs": obs[:max_zones],
        "fvgs": fvgs[:max_zones],
        "liquidity_pools": liq_pools[:max_zones],
    }


_NAME_CACHE = {}    # code -> name; warmed whenever a ctx resolves a name, so the
                    # ctx-less report paths (failed entries / chase / day-T) still
                    # get names instead of blank.


def stock_name(ctx, code):
    try:
        n = ctx.get_stock_name(code)
        if n:
            _NAME_CACHE[code] = n
            return n
    except Exception:
        pass
    return _NAME_CACHE.get(code, "")   # ctx None/failed -> last resolved name


def industry_of(code):
    f = _g("get_industry_name_of_stock")
    if f is None:
        return None
    try:
        return f("SW", code)
    except Exception:
        return None


# --- account / position with defensive field fallback ----------------
_POS_VOL = ("m_nVolume", "m_nVol", "volume")
_POS_CANUSE = ("m_nCanUseVolume", "m_nCanUse", "m_nAvailableVolume", "can_use_volume")
# m_dAvgOpenPrice can come back as DBL_MAX (1.79e308) on CREDIT accounts -> the
# real per-share avg cost is m_dOpenPrice; the DBL_MAX sentinel is rejected by
# the _price_ok guard so the fallback chain advances past it.
_POS_COST = ("m_dOpenPrice", "m_dAvgOpenPrice", "m_dPositionCost", "m_dAvgPrice",
             "m_dCostPrice", "avg_cost")
_POS_MKT = ("m_dMarketValue", "market_value")
_POS_LAST = ("m_dLastPrice", "last_price")
# prior trading-day close (raw, same basis as m_dLastPrice) -> day P&L base.
# Use the broker's settlement/prev-close, NOT md_ex 1d (which returns
# dividend-ADJUSTED closes that don't match the raw m_dLastPrice -> garbage day P&L).
_POS_PREVCLOSE = ("m_dLastSettlementPrice", "m_dPreSettlementPrice", "m_dSettlementPrice",
                  "m_dStockLastPrice", "prev_close")
_POS_PROFIT = ("m_dPositionProfit", "m_dFloatProfit", "position_profit")
_POS_PRATE = ("m_dProfitRate", "profit_rate")
_POS_INSTR = ("m_strInstrumentID", "m_strInstrument", "instrument")
_POS_EXCH = ("m_strExchangeID", "m_strExchange", "exchange")
_POS_OPENDATE = ("m_strOpenDate", "m_strBuildDate", "open_date")   # open date YYYYMMDD (for holding-days)
_ACC_AVAIL = ("m_dAvailable", "available")
_ACC_TOTAL = ("m_dBalance", "m_dAssureAsset", "m_dStockValue", "total_asset")
_ACC_MKT = ("m_dInstrumentValue", "m_dStockValue", "market_value")
# CREDIT (margin) account buying-power fields (per QMT KB / thinktrader dict):
#   m_dFinEnbuyBalance   = financing buy-able cash (rongzi ke-mai) -> financing avail
#   m_dAssureEnbuyBalance= collateral buy-able cash (own money in the credit acct)
#   m_dEnableBailBalance = available margin (bail) balance
#   m_dPurchasingPower   = broker-computed total purchasing power (if provided)
# Only meaningful on a CREDIT account; a normal STOCK account leaves them 0/absent.
_ACC_FIN_BUY = ("m_dFinEnbuyBalance", "fin_enbuy")           # financing buy-able cash
_ACC_ASSURE_BUY = ("m_dAssureEnbuyBalance", "assure_enbuy")  # collateral buy-able (own money)
_ACC_BAIL_AVAIL = ("m_dEnableBailBalance", "enable_bail")    # available margin (bail)
_ACC_POWER = ("m_dPurchasingPower", "purchasing_power")      # purchasing power (broker total)
_ACC_FIN_QUOTA = ("m_dFinEnableQuota", "fin_quota")          # remaining financing quota (rongzi keyong edu)
# NOTE (observed on real CREDIT broker accounts): some brokers return
# m_dFinEnbuyBalance / m_dAssureEnbuyBalance = DBL_MAX (1.79e308) sentinels (NOT usable
# numbers), m_dPurchasingPower = 0. The real usable financing is m_dFinEnableQuota
# and cash is m_dAvailable. So financing-avail must fall back to FinEnableQuota,
# and ALL of these must be read through a sentinel guard or buy_power explodes -> the
# /account POST then overflows DECIMAL(18,2) server-side and NO snapshot saves.


def _fin_ok(v):
    """Accept a real money amount; reject None/NaN/negative and DBL_MAX-style sentinels
    (broker fills 'not-applicable' credit fields with 1.79e308). Cap at 1e15 so a bad
    value can never overflow the server's DECIMAL(18,2)."""
    try:
        f = float(v)
    except Exception:
        return False
    if f != f:            # NaN
        return False
    return 0.0 <= f <= 1e15


def _fin_val(a, names):
    """Read a credit-account money field, sentinel-guarded -> 0.0 if absent/DBL_MAX/NaN."""
    v = _attr(a, names, 0.0, ok=_fin_ok)
    try:
        return float(v or 0.0)
    except Exception:
        return 0.0


def _attr(obj, names, default=None, ok=None):
    """First present attribute among names; ok(v) (if given) must also pass,
    else that candidate is skipped (used to reject DBL_MAX sentinels)."""
    for n in names:
        try:
            v = getattr(obj, n)
        except Exception:
            continue
        if v is None:
            continue
        if ok is not None and not ok(v):
            continue
        return v
    return default


def _price_ok(v):
    """Reject None / NaN / DBL_MAX sentinel / non-positive as a price."""
    try:
        v = float(v)
    except Exception:
        return False
    return v == v and 0.0 < v < 1e30


def query_positions(accid):
    """Return list of dict positions; [] if unavailable."""
    f = _g("get_trade_detail_data")
    if f is None or not accid:
        return []
    out = []
    try:
        rows = f(accid, _acct_ty(), "POSITION")
    except Exception as e:
        _log("POSITION query FAIL", repr(e))
        return []
    for r in rows or []:
        instr = _attr(r, _POS_INSTR, "")
        exch = _attr(r, _POS_EXCH, "")
        code = ("%s.%s" % (instr, exch)) if instr and exch else (instr or "")
        vol = int(_attr(r, _POS_VOL, 0) or 0)
        last = float(_attr(r, _POS_LAST, 0.0, ok=_price_ok) or 0.0)
        mv = float(_attr(r, _POS_MKT, 0) or 0)
        if mv <= 0 and last > 0 and vol > 0:
            mv = last * vol                          # fallback when broker omits market value
        out.append({
            "symbol": code,
            "volume": vol,
            "can_use_volume": int(_attr(r, _POS_CANUSE, 0) or 0),
            "avg_cost": float(_attr(r, _POS_COST, 0.0, ok=_price_ok) or 0.0),
            "last_price": last,                      # current price (m_dLastPrice)
            "market_value": mv,
            "prev_close": float(_attr(r, _POS_PREVCLOSE, 0.0, ok=_price_ok) or 0.0),  # broker prev-close (raw)
            "open_date": _digits(_attr(r, _POS_OPENDATE, "")),            # open date YYYYMMDD
            "position_profit": float(_attr(r, _POS_PROFIT, 0.0) or 0.0),   # floating P&L
            "profit_rate": float(_attr(r, _POS_PRATE, 0.0) or 0.0),        # P&L ratio (0..1)
        })
    return out


def query_account(accid):
    """Return dict account; {} if unavailable."""
    f = _g("get_trade_detail_data")
    if f is None or not accid:
        return {}
    try:
        rows = f(accid, _acct_ty(), "ACCOUNT")
    except Exception as e:
        _log("ACCOUNT query FAIL", repr(e))
        return {}
    if not rows:
        return {}
    a = rows[0]
    return {
        "available": float(_attr(a, _ACC_AVAIL, 0) or 0),
        "total_asset": float(_attr(a, _ACC_TOTAL, 0) or 0),
        "market_value": float(_attr(a, _ACC_MKT, 0) or 0),
        # CREDIT-account buying power (0 on a normal STOCK account). Sentinel-guarded:
        # this broker returns DBL_MAX for fin_enbuy/assure_enbuy -> _fin_val -> 0.0.
        "fin_enbuy": _fin_val(a, _ACC_FIN_BUY),
        "assure_enbuy": _fin_val(a, _ACC_ASSURE_BUY),
        "enable_bail": _fin_val(a, _ACC_BAIL_AVAIL),
        "purchasing_power": _fin_val(a, _ACC_POWER),
        "fin_quota": _fin_val(a, _ACC_FIN_QUOTA),   # remaining usable financing quota
    }


# --- broker DEAL (real fills) field fallback + parsing -----------------
# get_trade_detail_data(accid, type, "DEAL") / get_history_trade_detail_data
# return Deal objects. m_nDirection: 48 = ENTRUST_BUY, 49 = ENTRUST_SELL.
_DEAL_INSTR = ("m_strInstrumentID", "m_strInstrument", "instrument")
_DEAL_EXCH = ("m_strExchangeID", "m_strExchange", "exchange")
_DEAL_PRICE = ("m_dPrice", "price")
_DEAL_VOL = ("m_nVolume", "volume")
_DEAL_DIR = ("m_nDirection", "direction")            # 48 buy / 49 sell
_DEAL_DATE = ("m_strTradeDate", "trade_date")
_DEAL_TIME = ("m_strTradeTime", "trade_time")
_DEAL_FEE = ("m_dCommission", "m_dComission", "commission", "fee")  # broker typo'd both
_DEAL_ID = ("m_strTradeID", "trade_id")              # unique per broker deal -> dedup key
_DEAL_REMARK = ("m_strRemark", "remark")             # passorder strategyName -> 'XBY' for our orders
_DEAL_SYSID = ("m_strOrderSysID", "order_sysid")     # broker order number the deal belongs to


def _is_strategy_remark(remark):
    """True if a deal/order remark is one of THIS strategy's orders. passorder's
    strategyName='XBY' is written into m_strRemark, so any fill we placed carries a
    remark starting with 'XBY' (entry/add/exit/auction/chase all use 'XBY')."""
    try:
        return str(remark or "").strip().upper().startswith("XBY")
    except Exception:
        return False


def _deal_ms(date_s, time_s):
    """Broker trade date(YYYYMMDD) + time -> epoch ms (local). Defensive across
    broker formats ('HH:MM:SS' / 'HHMMSS' / 'YYYYMMDDHHMMSS'); now() on failure."""
    ds = _digits(date_s)
    digs = _digits(time_s)
    try:
        if len(ds) >= 8:
            y, mo, d = int(ds[0:4]), int(ds[4:6]), int(ds[6:8])
        else:
            lt = time.localtime(); y, mo, d = lt.tm_year, lt.tm_mon, lt.tm_mday
        hh = mm = ss = 0
        if len(digs) >= 6:                            # take last 6 digits as HHMMSS
            hh, mm, ss = int(digs[-6:-4]), int(digs[-4:-2]), int(digs[-2:])
        return int(time.mktime((y, mo, d, hh, mm, ss, 0, 0, -1)) * 1000)
    except Exception:
        return int(time.time() * 1000)


def _deal_to_order(r):
    """Map one broker Deal object -> /orders item (REAL fill: price/volume/time/fee
    are the actual execution, not the strategy's limit cap). order_ref = 'BK-'+tradeID
    so re-reporting is idempotent (server dedups on (client_id, order_ref))."""
    instr = _attr(r, _DEAL_INSTR, ""); exch = _attr(r, _DEAL_EXCH, "")
    code = ("%s.%s" % (instr, exch)) if (instr and exch) else (instr or "")
    if not code:
        return None
    direction = int(_attr(r, _DEAL_DIR, 0) or 0)
    offset = _attr(r, _DEAL_OFFSET, None)             # EOffset_Flag_Type: 48 Open / 49 Close / 50-52 ForceClose/Today/Yesterday
    try:
        off = int(offset) if offset is not None and str(offset) != "" else None
    except Exception:
        off = None
    # Side = buy(open) / sell(close). CRITICAL for CREDIT (margin/collateral) accounts:
    # the broker stamps m_nDirection=48(ENTRUST_BUY) on BOTH legs, so direction alone
    # maps every sell to "buy" and the sell legs vanish (realized P&L stuck at 0). The
    # authoritative discriminator is m_nOffsetFlag (official EOffset_Flag_Type): any Close
    # variant (49 Close / 50 ForceClose / 51 CloseToday / 52 CloseYesterday / 53) reduces
    # the position -> SELL; Open(48) -> BUY. Fall back to direction when offset is absent.
    if direction == 49 or (off is not None and off in (49, 50, 51, 52, 53)):
        side = "sell"
    elif direction == 48 or off == 48:
        side = "buy"
    else:
        side = None
    if side is None:
        return None
    px = float(_attr(r, _DEAL_PRICE, 0.0, ok=_price_ok) or 0.0)
    vol = int(_attr(r, _DEAL_VOL, 0) or 0)
    if px <= 0 or vol <= 0:
        return None
    fee = float(_attr(r, _DEAL_FEE, 0.0) or 0.0)
    tid = str(_attr(r, _DEAL_ID, "") or "")
    ts = _deal_ms(_attr(r, _DEAL_DATE, ""), _attr(r, _DEAL_TIME, ""))
    ref = ("BK-%s" % tid) if tid else ("BK-%s-%s-%d" % (code.split(".")[0], side, ts))
    remark = str(_attr(r, _DEAL_REMARK, "") or "")
    sysid = str(_attr(r, _DEAL_SYSID, "") or "")
    return {"order_ref": ref, "symbol": code, "side": side,
            "price": round(px, 3), "volume": vol,
            "fill_price": round(px, 3), "fill_volume": vol, "fee": round(fee, 2),
            "status": "filled", "order_time": ts, "fill_time": ts, "origin": "broker",
            "remark": remark, "order_sysid": sysid, "offset": offset,
            "strategy": _is_strategy_remark(remark)}


_DEAL_OFFSET = ("m_nOffsetFlag", "offset")           # EOffset_Flag_Type: 48 Open / 49 Close / 50-52 ForceClose/Today/Yesterday
_DEAL_DIAG_DONE = set()


def _diag_deals(rows, tag):
    """One-time(per tag) diagnostic: dump what the broker DEAL query actually returns
    so we can see WHY sells are not captured (e.g. a credit-account sell whose
    m_nDirection is not 49). Logs distinct direction values + a sample per direction.
    Safe (read-only)."""
    if tag in _DEAL_DIAG_DONE or not rows:
        return
    _DEAL_DIAG_DONE.add(tag)
    try:
        by_dir = {}
        by_off = {}
        for r in rows:
            d = _attr(r, _DEAL_DIR, None)
            key = repr(d)
            if key not in by_dir:
                by_dir[key] = {"n": 0, "sample": {
                    "dir": d, "offset": _attr(r, _DEAL_OFFSET, None),
                    "code": "%s.%s" % (_attr(r, _DEAL_INSTR, ""), _attr(r, _DEAL_EXCH, "")),
                    "vol": _attr(r, _DEAL_VOL, None), "px": _attr(r, _DEAL_PRICE, None)}}
            by_dir[key]["n"] += 1
            ok = repr(_attr(r, _DEAL_OFFSET, None))    # offset distribution = true buy/sell key for CREDIT
            by_off[ok] = by_off.get(ok, 0) + 1
        mapped = [o for o in (_deal_to_order(r) for r in rows) if o]
        nb = sum(1 for o in mapped if o["side"] == "buy")
        ns = sum(1 for o in mapped if o["side"] == "sell")
        _log("DEAL DIAG %s" % tag, {"total": len(rows), "mapped": len(mapped),
             "mapped_buys": nb, "mapped_sells": ns,
             "by_direction": by_dir, "by_offset": by_off})
        _flush_logs()
    except Exception as e:
        _log("DEAL DIAG ERROR", repr(e))


def query_deals(accid):
    """Today's REAL broker fills (Deal objects) -> /orders items. [] if unavailable."""
    f = _g("get_trade_detail_data")
    if f is None or not accid:
        return []
    try:
        rows = f(accid, _acct_ty(), "DEAL")
    except Exception as e:
        _log("DEAL query FAIL", repr(e)); return []
    _diag_deals(rows, "today")
    return [o for o in (_deal_to_order(r) for r in (rows or [])) if o]


def query_history_deals(accid, start_yyyymmdd, end_yyyymmdd):
    """Historical broker fills over [start,end] (YYYYMMDD) -> /orders items. Used to
    backfill buy legs for positions opened before the server began tracking (the
    root cause of per-stock realized P&L showing 0). [] if API/account missing."""
    f = _g("get_history_trade_detail_data")
    if f is None or not accid:
        if f is None:
            _log("hist deal fn MISSING", {"need": "get_history_trade_detail_data"})
        return []
    try:
        rows = f(accid, _acct_ty(), "DEAL", str(start_yyyymmdd), str(end_yyyymmdd))
    except Exception as e:
        _log("HIST DEAL query FAIL", repr(e)); return []
    _diag_deals(rows, "history")
    return [o for o in (_deal_to_order(r) for r in (rows or [])) if o]


def _real_held_symbols(ctx):
    """Symbols held in the REAL broker account (JUNZHI_ACCID + live type),
    independent of BACKTEST. Used as the backtest universe until the auto stock
    pool logic lands; trading itself still runs on the virtual backtest account."""
    f = _g("get_trade_detail_data")
    if f is None or not JUNZHI_ACCID:
        return []
    try:
        rows = f(JUNZHI_ACCID, _ACCT_TYPE, "POSITION")
    except Exception:
        return []
    out = []
    for r in rows or []:
        instr = _attr(r, _POS_INSTR, ""); exch = _attr(r, _POS_EXCH, "")
        code = ("%s.%s" % (instr, exch)) if (instr and exch) else (instr or "")
        if code and int(_attr(r, _POS_VOL, 0) or 0) > 0:
            out.append(code)
    return out


_ORDER_SEQ = [0]              # monotonic order_ref counter (process-wide)
_ORDER_DIAG = [0]             # log the raw order_shares return for the first few orders


def _capped_price(side, ref_price, premium_pct):
    """Buy/sell price with a max deviation cap from the signal price:
    buy = ref*(1+prem) (willing to pay up to +prem%), sell = ref*(1-prem)
    (willing to sell down to -prem%). prem in PERCENT (e.g. 2 -> 2%)."""
    prem = float(premium_pct or 0) / 100.0
    r = float(ref_price or 0)
    if r <= 0:
        return r
    p = r * (1.0 + prem) if side == "buy" else r * (1.0 - prem)
    return round(p, 2)                                # A-share tick rounding


def _is_star_board(code):
    """True for SSE STAR Market (688xxx / 689xxx): buy min 200 shares, step 1."""
    c = (code or "").split(".")[0].strip()
    return c.startswith("688") or c.startswith("689")


def normalize_order_qty(code, side, raw_qty, full_close=False):
    """A-share board-compliant share quantity normalization.
      - STAR (688/689) BUY : min 200 shares, step 1 (returns 0 if < 200).
      - Other boards BUY   : min 100 shares, step 100 (returns 0 if < 100).
      - SELL full_close    : exact integer shares (allows odd lots < 100 / < 200 to clear).
      - SELL partial       : STAR step 1 (min 1); others step 100 (min 100, else 0).
    """
    q = int(math.floor(float(raw_qty or 0)))
    if q <= 0:
        return 0
    star = _is_star_board(code)
    if str(side).lower() == "sell":
        if full_close:
            return q
        return q if star else (q // 100) * 100
    # buy
    if star:
        return q if q >= 200 else 0
    return (q // 100) * 100


class ComplianceGuard:
    """2025-07-07 SSE/SZSE/BSE programmatic trading compliance & pre-trade risk guard.
    Tracks per-second order+cancel rate (<300/s exchange HFT line), daily total
    (<20,000/day HFT line), cancel ratio, single-order notional cap, duplicate
    signal cooldown, and local kill-switch state. Pure stdlib, zero extra imports."""

    def __init__(self, per_sec_hard=150, daily_hard=18000, cancel_ratio_hard=0.80,
                 max_single_amount=0.0, dup_cooldown_sec=2.0):
        self.per_sec_hard = int(per_sec_hard)
        self.daily_hard = int(daily_hard)
        self.cancel_ratio_hard = float(cancel_ratio_hard)
        self.max_single_amount = float(max_single_amount)
        self.dup_cooldown_sec = float(dup_cooldown_sec)
        self.day = ""
        self.orders_today = 0
        self.cancels_today = 0
        self.blocked_today = 0
        self.peak_per_sec = 0
        self.kill_switched = False
        self._sec_events = []      # sliding 1-second unix timestamps
        self._last_sig = {}        # (side, code) -> last unix timestamp

    def _roll(self, now, day_str=None):
        d = day_str or time.strftime("%Y%m%d", time.localtime(now))
        if d != self.day:
            self.day = d
            self.orders_today = 0
            self.cancels_today = 0
            self.blocked_today = 0
            self.peak_per_sec = 0
            self._sec_events = []
            self._last_sig = {}

    def _trim_sec(self, now):
        cutoff = now - 1.0
        if self._sec_events and self._sec_events[0] < cutoff:
            self._sec_events = [t for t in self._sec_events if t >= cutoff]

    def sync_limits(self, cfg):
        if cfg is None:
            return
        try:
            self.per_sec_hard = max(1, int(cfg.p("max_orders_per_sec", 150)))
            self.daily_hard = max(100, int(cfg.p("daily_order_hard_limit", 18000)))
            self.cancel_ratio_hard = float(cfg.p("max_cancel_ratio", 0.80))
            self.max_single_amount = max(0.0, float(cfg.p("max_single_order_amount", 0.0)))
            self.dup_cooldown_sec = max(0.0, float(cfg.p("dup_order_cooldown_sec", 2.0)))
        except Exception:
            pass

    def allow_order(self, side, code, price, qty, is_chase_requote=False, now=None, day_str=None):
        t = time.time() if now is None else float(now)
        self._roll(t, day_str)
        self._trim_sec(t)
        if self.kill_switched:
            self.blocked_today += 1
            return (False, "kill_switched")
        total = self.orders_today + self.cancels_today
        if total >= self.daily_hard:
            self.blocked_today += 1
            return (False, "daily_order_limit")
        if len(self._sec_events) >= self.per_sec_hard:
            self.blocked_today += 1
            return (False, "per_sec_rate_limit")
        if is_chase_requote and self.orders_today >= 20:
            if (float(self.cancels_today) / float(self.orders_today)) >= self.cancel_ratio_hard:
                self.blocked_today += 1
                return (False, "cancel_ratio_limit")
        notional = float(price or 0.0) * float(qty or 0)
        if self.max_single_amount > 0.0 and notional > self.max_single_amount:
            self.blocked_today += 1
            return (False, "single_order_notional_limit")
        if (not is_chase_requote) and self.dup_cooldown_sec > 0.0:
            key = (str(side).lower(), str(code).upper())
            prev = self._last_sig.get(key, 0.0)
            if (t - prev) < self.dup_cooldown_sec:
                self.blocked_today += 1
                return (False, "duplicate_order_cooldown")
            self._last_sig[key] = t
        return (True, "")

    def record_order(self, now=None, day_str=None):
        t = time.time() if now is None else float(now)
        self._roll(t, day_str)
        self._trim_sec(t)
        self.orders_today += 1
        self._sec_events.append(t)
        if len(self._sec_events) > self.peak_per_sec:
            self.peak_per_sec = len(self._sec_events)

    def record_cancel(self, now=None, day_str=None):
        t = time.time() if now is None else float(now)
        self._roll(t, day_str)
        self._trim_sec(t)
        self.cancels_today += 1
        self._sec_events.append(t)
        if len(self._sec_events) > self.peak_per_sec:
            self.peak_per_sec = len(self._sec_events)

    def can_cancel_for_chase(self, now=None, day_str=None):
        t = time.time() if now is None else float(now)
        self._roll(t, day_str)
        self._trim_sec(t)
        if self.kill_switched:
            return False
        if (self.orders_today + self.cancels_today) >= self.daily_hard:
            return False
        if self.orders_today >= 20 and (float(self.cancels_today) / float(self.orders_today)) >= self.cancel_ratio_hard:
            return False
        return len(self._sec_events) < self.per_sec_hard

    def snapshot(self, now=None):
        t = time.time() if now is None else float(now)
        self._roll(t)
        return {
            "orders_today": self.orders_today,
            "cancels_today": self.cancels_today,
            "peak_per_sec": self.peak_per_sec,
            "blocked_today": self.blocked_today,
            "kill_switched": bool(self.kill_switched),
        }


_COMPLIANCE = ComplianceGuard()


def _is_reverse_repo_code(code):
    c = str(code or "").strip().upper().split(".")[0]
    return c.startswith("2040") or c.startswith("2041") or c.startswith("1318")


class StrategyProtectionGuard:
    """Dynamic strategy-level circuit breaker (clean-room pure stdlib):
      1. Per-symbol stop-loss cooldown (blocks re-entering the same stopped symbol)
      2. Rolling stop-loss guard (K losing stop-losses inside window -> global buy lock)
      3. Rolling equity max-drawdown guard (drawdown >= threshold -> global buy lock)
    HARD INVARIANT: locks ONLY block new entries (buy); sells/exits/stop-losses ALWAYS pass."""

    def __init__(self, enabled=True, symbol_sl_cooldown_sec=86400.0,
                 sl_guard_count=3, sl_guard_window_sec=86400.0, sl_guard_lock_sec=86400.0,
                 max_dd_pct=0.05, dd_window_sec=432000.0, dd_lock_sec=86400.0):
        self.enabled = bool(enabled)
        self.symbol_sl_cooldown_sec = max(0.0, float(symbol_sl_cooldown_sec))
        self.sl_guard_count = max(0, int(sl_guard_count))
        self.sl_guard_window_sec = max(60.0, float(sl_guard_window_sec))
        self.sl_guard_lock_sec = max(60.0, float(sl_guard_lock_sec))
        self.max_dd_pct = max(0.0, float(max_dd_pct))
        self.dd_window_sec = max(300.0, float(dd_window_sec))
        self.dd_lock_sec = max(60.0, float(dd_lock_sec))
        self.global_lock_until = 0.0
        self.global_lock_reason = ""
        self.symbol_locks = {}       # SYMBOL -> unlock epoch sec
        self.sl_events = []          # list of (ts, symbol, pnl_pct)
        self.equity_samples = []     # list of (ts, total_asset)
        self.rolling_drawdown_pct = 0.0
        self.blocked_entries = 0
        self._state_file = ""

    def bind_file(self, path):
        self._state_file = str(path or "")

    def sync_limits(self, cfg):
        if cfg is None:
            return
        try:
            self.enabled = bool(cfg.p("prot_enabled", True))
            self.symbol_sl_cooldown_sec = max(0.0, float(cfg.p("prot_symbol_sl_cooldown_sec", 86400)))
            self.sl_guard_count = max(0, int(cfg.p("prot_sl_guard_count", 3)))
            self.sl_guard_window_sec = max(60.0, float(cfg.p("prot_sl_guard_window_sec", 86400)))
            self.sl_guard_lock_sec = max(60.0, float(cfg.p("prot_sl_guard_lock_sec", 86400)))
            self.max_dd_pct = max(0.0, float(cfg.p("prot_max_dd_pct", 0.05)))
            self.dd_window_sec = max(300.0, float(cfg.p("prot_dd_window_sec", 432000)))
            self.dd_lock_sec = max(60.0, float(cfg.p("prot_dd_lock_sec", 86400)))
        except Exception:
            pass

    def _prune(self, now):
        if self.global_lock_until > 0.0 and now >= self.global_lock_until:
            self.global_lock_until = 0.0
            self.global_lock_reason = ""
        expired = [k for k, v in self.symbol_locks.items() if now >= v]
        for k in expired:
            del self.symbol_locks[k]
        sl_cut = now - self.sl_guard_window_sec
        if self.sl_events:
            self.sl_events = [e for e in self.sl_events if e[0] >= sl_cut]
        dd_cut = now - self.dd_window_sec
        if self.equity_samples:
            self.equity_samples = [e for e in self.equity_samples if e[0] >= dd_cut]
            if len(self.equity_samples) > 512:
                self.equity_samples = self.equity_samples[-512:]

    def record_stop_loss(self, code, pnl_pct=-0.01, now=None):
        t = time.time() if now is None else float(now)
        self._prune(t)
        sym = str(code or "").strip().upper()
        if sym and self.symbol_sl_cooldown_sec > 0.0:
            self.symbol_locks[sym] = max(self.symbol_locks.get(sym, 0.0), t + self.symbol_sl_cooldown_sec)
        if float(pnl_pct) < 0.0:
            self.sl_events.append((t, sym, float(pnl_pct)))
            if self.sl_guard_count > 0 and len(self.sl_events) >= self.sl_guard_count:
                until = t + self.sl_guard_lock_sec
                if until > self.global_lock_until:
                    self.global_lock_until = until
                    self.global_lock_reason = "stoploss_guard"
        self.save()

    def record_equity(self, total_asset, now=None):
        val = float(total_asset or 0.0)
        if not (val > 0.0 and math.isfinite(val)):
            return
        t = time.time() if now is None else float(now)
        self._prune(t)
        if (not self.equity_samples) or (t - self.equity_samples[-1][0] >= 60.0):
            self.equity_samples.append((t, val))
        else:
            self.equity_samples[-1] = (t, val)
        peak = max(v for _, v in self.equity_samples)
        dd = max(0.0, (peak - val) / peak) if peak > 0.0 else 0.0
        self.rolling_drawdown_pct = dd
        if self.enabled and self.max_dd_pct > 0.0 and dd >= self.max_dd_pct:
            until = t + self.dd_lock_sec
            if until > self.global_lock_until:
                self.global_lock_until = until
                self.global_lock_reason = "max_drawdown"
                self.save()

    def allow_entry(self, code, now=None):
        if not self.enabled:
            return (True, "")
        t = time.time() if now is None else float(now)
        self._prune(t)
        if self.global_lock_until > t:
            self.blocked_entries += 1
            return (False, "protection_%s" % (self.global_lock_reason or "locked"))
        sym = str(code or "").strip().upper()
        if sym and self.symbol_locks.get(sym, 0.0) > t:
            self.blocked_entries += 1
            return (False, "protection_symbol_cooldown")
        return (True, "")

    def allow_order(self, side, code, now=None):
        """Sells / exits / stop-losses / reverse-repo are NEVER blocked by strategy protections."""
        if str(side or "").strip().lower() != "buy":
            return (True, "")
        if _is_reverse_repo_code(code):
            return (True, "")
        return self.allow_entry(code, now=now)

    def clear_locks(self):
        self.global_lock_until = 0.0
        self.global_lock_reason = ""
        self.symbol_locks = {}
        self.sl_events = []
        self.save()

    def snapshot(self, now=None):
        t = time.time() if now is None else float(now)
        self._prune(t)
        return {
            "enabled": bool(self.enabled),
            "global_locked": bool(self.global_lock_until > t),
            "global_lock_reason": self.global_lock_reason if self.global_lock_until > t else "",
            "global_lock_until": int(self.global_lock_until) if self.global_lock_until > t else 0,
            "symbol_locks": len(self.symbol_locks),
            "recent_sl_count": len(self.sl_events),
            "rolling_drawdown_pct": round(float(self.rolling_drawdown_pct), 4),
            "blocked_entries": int(self.blocked_entries),
        }

    def save(self, path=None):
        target = str(path or self._state_file or "")
        if not target:
            return
        try:
            payload = {
                "global_lock_until": self.global_lock_until,
                "global_lock_reason": self.global_lock_reason,
                "symbol_locks": self.symbol_locks,
                "sl_events": self.sl_events[-64:],
                "equity_samples": self.equity_samples[-128:],
                "blocked_entries": self.blocked_entries,
            }
            tmp = target + ".tmp"
            with open(tmp, "w") as f:
                f.write(json.dumps(payload))
            os.replace(tmp, target)
        except Exception:
            pass

    def load(self, path=None, now=None):
        target = str(path or self._state_file or "")
        if path:
            self._state_file = target
        if not target or not os.path.exists(target):
            return False
        try:
            with open(target, "r") as f:
                d = json.loads(f.read()) or {}
            self.global_lock_until = float(d.get("global_lock_until", 0.0) or 0.0)
            self.global_lock_reason = str(d.get("global_lock_reason", "") or "")
            self.symbol_locks = {str(k).upper(): float(v) for k, v in (d.get("symbol_locks") or {}).items()}
            self.sl_events = [(float(e[0]), str(e[1]), float(e[2])) for e in (d.get("sl_events") or []) if len(e) >= 3]
            self.equity_samples = [(float(e[0]), float(e[1])) for e in (d.get("equity_samples") or []) if len(e) >= 2]
            self.blocked_entries = int(d.get("blocked_entries", 0) or 0)
            self._prune(time.time() if now is None else float(now))
            return True
        except Exception:
            return False


_PROTECTIONS = StrategyProtectionGuard()


def plan_reverse_repo(available_cash, cfg, sh_yield=0.0, sz_yield=0.0, interest_days=1):
    """Pure-function idle cash reverse repo planner (204001.SH / 131810.SZ).
    Returns (plan_dict, '') when executable, or (None, skip_reason) otherwise.
    Both SSE 204001.SH and SZSE 131810.SZ require 1000-RMB increments (10 bond lots @ 100 RMB)."""
    if cfg is None or not bool(cfg.p("reverse_repo_enabled", False)):
        return (None, "disabled")
    avail = float(available_cash or 0.0)
    reserve = max(0.0, float(cfg.p("reserve_cash", 0.0) or 0.0))
    buf = max(0.0, float(cfg.p("reverse_repo_buffer", 2000.0) or 0.0))
    usable = avail - reserve - buf
    if usable < 1000.0:
        return (None, "insufficient_cash")
    units = int(usable // 1000.0)
    amount = float(units * 1000)
    lots = units * 10
    sh_y = float(sh_yield or 0.0)
    sz_y = float(sz_yield or 0.0)
    if sh_y <= 0.0 and sz_y <= 0.0:
        return (None, "no_yield_quote")
    if sh_y >= sz_y:
        code, best_yield = "204001.SH", sh_y
    else:
        code, best_yield = "131810.SZ", sz_y
    min_y = max(0.0, float(cfg.p("reverse_repo_min_yield", 1.8) or 0.0))
    days = max(1, int(interest_days or 1))
    # Holiday multi-day interest bonus (>=3 calendar days): allow 20% lower nominal rate
    eff_min = min_y * 0.8 if days >= 3 else min_y
    if best_yield < eff_min:
        return (None, "yield_below_threshold")
    return ({
        "code": code,
        "yield_pct": round(best_yield, 3),
        "amount": round(amount, 2),
        "lots": int(lots),
        "interest_days": days,
        "remark": "XBY_REPO",
    }, "")


def _reverse_repo_tick(drv, ctx, acc, day, hhmm):
    """Late-session idle cash reverse repo (14:55..14:59, at most once/day, opt-in only)."""
    if BACKTEST or (not LIVE_TRADING) or _instance_stale():
        return
    if (not drv.cfg.running) or (not drv.cfg.authorized):
        return
    if not bool(drv.cfg.p("reverse_repo_enabled", False)):
        return
    if getattr(drv, "_repo_done_day", "") == day:
        return
    lo = _hhmm(drv.cfg.p("reverse_repo_start_hhmm", "14:55"), 1455)
    hi = _hhmm(drv.cfg.p("reverse_repo_end_hhmm", "14:59"), 1459)
    if not (lo <= hhmm <= hi):
        return
    sh_y = _cur_price(ctx, "204001.SH", 0.0)
    sz_y = _cur_price(ctx, "131810.SZ", 0.0)
    plan, reason = plan_reverse_repo(acc.get("available", 0.0), drv.cfg, sh_yield=sh_y, sz_yield=sz_y)
    if plan is None:
        return
    drv._repo_done_day = day
    f = _g("passorder")
    accid = _acct()
    if f is None or not accid:
        return
    _COMPLIANCE.sync_limits(drv.cfg)
    ok_c, why = _COMPLIANCE.allow_order("sell", plan["code"], plan["yield_pct"], plan["lots"])
    if not ok_c:
        _log("reverse_repo BLOCKED (%s)" % why, plan)
        return
    try:
        # Reverse repo lending in QMT uses opType=24 (sell bond) with remark XBY_REPO
        rv = f(24, 1101, accid, plan["code"], 14, float(plan["yield_pct"]), int(plan["lots"]), "XBY_REPO", 1, ctx)
        if _passorder_rv_ok(rv):
            _COMPLIANCE.record_order()
            _log("reverse_repo SUBMITTED", plan)
        else:
            _log("reverse_repo REJECTED", {"plan": plan, "ret": repr(rv)})
    except Exception as e:
        _log("reverse_repo ERROR", repr(e))


def compute_chase_step(price, cfg=None):
    """Adaptive price step for chase orders: default 0.2% of price (min 0.01 RMB),
    avoiding fixed 0.10 RMB over-jumping the 2% cage on low-priced stocks."""
    px = float(price or 0.0)
    if cfg is not None:
        explicit_tick = cfg.p("chase_tick", None)
        if explicit_tick is not None:
            try:
                tv = float(explicit_tick)
                if tv > 0:
                    return round(tv, 2)
            except Exception:
                pass
        step_pct = float(cfg.p("chase_step_pct", CHASE_STEP_PCT * 100.0)) / 100.0
    else:
        step_pct = CHASE_STEP_PCT
    return max(0.01, round(px * max(0.0005, step_pct), 2))


def _passorder_rv_ok(rv):
    """JunZhi passorder returns None on fire-and-forget success or negative int / False on error."""
    if rv is False:
        return False
    if isinstance(rv, (int, float)) and not isinstance(rv, bool) and rv < 0:
        return False
    return True


def _slice_qty(total_shares, price, slice_amt, max_orders, code="", side="buy", full_close=False):
    """Split a large order into board-compliant child lots (n <= max_orders).
    STAR (688/689) buys ensure every child lot >= 200 shares; full-close sells
    preserve odd-lot remainders so <100 shares are never stranded."""
    star = _is_star_board(code)
    is_sell = str(side).lower() == "sell"
    total_shares = normalize_order_qty(code, side, total_shares, full_close=full_close)
    if total_shares <= 0 or price <= 0:
        return []
    amt = total_shares * price
    if slice_amt <= 0 or amt <= slice_amt:
        return [total_shares]
    min_lot = 1 if (is_sell and star) else (200 if (star and not is_sell) else 100)
    if is_sell and total_shares < min_lot:
        return [total_shares]
    n = int(math.ceil(amt / float(slice_amt)))
    if max_orders > 0:
        n = min(n, int(max_orders))
    max_feasible = max(1, total_shares // min_lot)
    n = max(1, min(n, max_feasible))
    if n == 1:
        return [total_shares]
    step = 1 if star else 100
    lot = int(math.floor(total_shares / float(n) / float(step))) * step
    if lot < min_lot:
        lot = min_lot
    out = [lot] * (n - 1)
    last = total_shares - lot * (n - 1)
    if last >= min_lot or (is_sell and full_close and last > 0):
        out.append(last)
    elif out and last > 0:
        out[-1] += last
    return [q for q in out if q > 0]


def place_order(ctx, accid, side, code, ref_price, volume, cfg=None, full_close=False):
    """side: 'buy'|'sell'. Returns list of {ref,qty,price,ok} child orders.
    Uses passorder for BOTH modes (quickTrade=2 in backtest, quickTrade=1 live).
    Enforces board lot rules (STAR 688/689 min 200 buy, full-close odd-lot sell)
    and 2025-07-07 ComplianceGuard limits on live orders."""
    f = _g("passorder")
    if f is None or not accid or volume <= 0:
        if f is None:
            _log("order fn MISSING", {"need": "passorder"})
        return []
    if (not BACKTEST) and _instance_stale():
        _log("order BLOCKED (stale instance) %s %s" % (side, code), {"vol": volume})
        return []
    bt = BACKTEST
    prem = float(cfg.p("exec_premium_pct", 2)) if cfg else 2.0
    cap_px = _capped_price(side, ref_price, prem)
    op = _optype(ctx, side, code, cfg, bt)
    if bt:
        vol = normalize_order_qty(code, side, volume, full_close=full_close)
        if vol <= 0:
            return []
        _ORDER_SEQ[0] += 1
        ref = "XBY-%s-%d-%d" % (code.split(".")[0], int(time.time() * 1000), _ORDER_SEQ[0])
        ok = True; rv = None
        try:
            rv = f(op, 1101, accid, code, 5, -1, int(vol), "XBY", 2, ctx)
            if not _passorder_rv_ok(rv):
                ok = False
        except Exception as e:
            ok = False
            _log("order FAIL %s %s" % (side, code), repr(e))
        if _ORDER_DIAG[0] < 4:
            _ORDER_DIAG[0] += 1
            _log("passorder RET", {"op": op, "code": code, "vol": vol,
                 "acct": accid, "qt": 2, "ret": repr(rv)})
        return [{"ref": ref, "qty": vol, "price": float(ref_price), "ok": ok}]
    # ---- LIVE: protection guard + compliance guard + board-aware slicing + return-code check ----
    _PROTECTIONS.sync_limits(cfg)
    p_ok, p_reason = _PROTECTIONS.allow_order(side, code)
    if not p_ok:
        _log("order BLOCKED (%s) %s %s" % (p_reason, side, code), {"vol": volume})
        return [{"ref": "", "qty": int(volume), "price": float(ref_price), "ok": False,
                 "order_sysid": "", "blocked": p_reason}]
    _COMPLIANCE.sync_limits(cfg)
    slice_amt = float(cfg.p("slice_amount", 200000)) if cfg else 200000.0
    max_ord = int(cfg.p("max_orders_per_sec", 150)) if cfg else 150
    lots = _slice_qty(volume, cap_px or ref_price, slice_amt, max_ord,
                      code=code, side=side, full_close=full_close)
    out = []
    for idx_lot, q in enumerate(lots):
        allowed, block_reason = _COMPLIANCE.allow_order(
            side, code, ref_price, q, is_chase_requote=(idx_lot > 0))
        if not allowed:
            _log("order BLOCKED (%s) %s %s" % (block_reason, side, code), {"qty": q})
            out.append({"ref": "", "qty": int(q), "price": float(ref_price), "ok": False,
                        "order_sysid": "", "blocked": block_reason})
            break
        _ORDER_SEQ[0] += 1
        ref = "XBY-%s-%d-%d" % (code.split(".")[0], int(time.time() * 1000), _ORDER_SEQ[0])
        ok = True
        try:
            rv = f(op, 1101, accid, code, 14, float(ref_price), int(q), "XBY", 1, ctx)
            if not _passorder_rv_ok(rv):
                ok = False
                _log("order REJECTED %s %s" % (side, code), {"ret": repr(rv), "qty": q})
            else:
                _COMPLIANCE.record_order()
        except Exception as e:
            ok = False
            _log("order FAIL %s %s" % (side, code), repr(e))
        sysid = _last_order_sysid(accid) if ok else ""
        out.append({"ref": ref, "qty": int(q), "price": float(ref_price), "ok": ok,
                    "order_sysid": sysid})
        if max_ord > 0 and len(lots) > 1:
            try:
                time.sleep(1.0 / float(max_ord))
            except Exception:
                pass
    return out


def _last_order_sysid(accid):
    """Broker order number (m_strOrderSysID) of the most recent order this
    strategy ('XBY') placed on `accid`. '' when unavailable. Read-only, best-effort."""
    g = _g("get_last_order_id")
    if g is None or not accid:
        return ""
    try:
        oid = g(accid, _acct_ty(), "order", "XBY")
    except Exception as e:
        _log("get_last_order_id FAIL", repr(e)); return ""
    return str(oid) if oid not in (None, "", 0, "0") else ""


def _optype(ctx, side, code, cfg, bt):
    """passorder opType: normal STOCK 23 buy/24 sell; CREDIT 33/34 collateral, 27 =
    financed buy when use_margin_financing + eligible (live only)."""
    margin_on = bool(cfg.p("use_margin_financing", False)) if cfg else False
    if _acct_ty() == "CREDIT":
        if side == "buy":
            return 27 if (margin_on and not bt and _margin_eligible(ctx, code)) else 33
        return 34
    return 23 if side == "buy" else 24


# ---- price-chase limit execution (cancel + re-quote until filled) ------------
PRTYPE_FIX     = 11           # passorder prType: fixed/limit price (vs 5 latest / 14 opponent)
PRTYPE_AFTER_FIX = 49         # passorder prType: after-hours fixed-price (PRTP_AFTER_FIX;
                              # STAR/ChiNext 15:05-15:30, price = day's close)
CHASE_STEP_PCT  = 0.002       # adaptive step: 0.2% over(buy)/under(sell) current price (min 0.01)
CHASE_TICK      = 0.0         # 0 = use adaptive CHASE_STEP_PCT (legacy fixed RMB override if > 0)
CHASE_PREMIUM   = 0.02        # cap = start price * (1 +/- 2%, aligned with exchange price cage)
CHASE_INTERVAL  = 3.0         # base seconds unfilled before stepped-backoff cancel+requote
CHASE_MAX_TRIES = 6           # compliance safety: avoid 40x rapid cancel bursts (2025-07-07 rule)
_ORD_STATUS = ("m_nOrderStatus", "order_status")
_ORD_TRADED = ("m_nVolumeTraded", "traded_volume")
_ORD_AVGPX  = ("m_dTradedPrice", "traded_price")
_ORD_ST_FILLED = 56          # filled (55 partial / 53,54 canceled / 57 junk / 48-52 pending)


def _cur_price(ctx, code, fallback=0.0):
    """Latest price proxy (1m close). Chase loop + cap absorb the lag."""
    try:
        rec = md_ex(ctx, ["close"], [code], "1m", 1).get(code, {})
        cl = rec.get("close") or []
        if cl and float(cl[-1]) > 0:
            return float(cl[-1])
    except Exception:
        pass
    return float(fallback or 0.0)


def _with_exchange(code):
    """Ensure an A-share code carries its exchange suffix (QMT quote/order APIs need
    the full '001399.SZ' form; a bare 6-digit code returns no quote -> 'no price').
    Rule (purely from the code segment, no network):
      SZ: 0/2/3 (main / B / ChiNext);  SH: 6/5/9 (main / fund / B / STAR 68*);
      BJ: 4/8 (Beijing exchange / NEEQ).  Unknown -> returned unchanged."""
    c = (code or "").strip().upper()
    if not c or "." in c:
        return c
    digits = c
    if len(digits) != 6 or not digits.isdigit():
        return c
    h = digits[0]
    if h in ("0", "2", "3"):
        return digits + ".SZ"
    if h in ("6", "5", "9"):
        return digits + ".SH"
    if h in ("4", "8"):
        return digits + ".BJ"
    return c


def _price_band(code):
    """A-share daily price-limit band as a fraction (0.10 = +/-10%). Main board
    (60*/00*) = 10%; STAR 688* / ChiNext 30* = 20%; Beijing 8*/4*/92* = 30%.
    ST (+/-5%) is not detectable from the code alone -> treated as its board's band
    (the broker clamps an over-wide limit order, so a guaranteed-fill auction order
    still rests at the true limit)."""
    c = code.split(".")[0]
    if c.startswith("688") or c.startswith("689") or c.startswith("30"):
        return 0.20
    if c.startswith("8") or c.startswith("4") or c.startswith("92"):
        return 0.30
    return 0.10


def _limit_prices(code, prev_close):
    """(limit_up, limit_down) for the day from the prior close and the board band.
    Used for guaranteed-fill auction orders (sell @ limit-down, weight-9 buy @
    limit-up). Returns (0.0, 0.0) if prev_close is unknown."""
    pc = float(prev_close or 0.0)
    if pc <= 0:
        return (0.0, 0.0)
    band = _price_band(code)
    return (round(pc * (1.0 + band), 2), round(pc * (1.0 - band), 2))


def _maybe_redownload_stale(drv, ctx, code, front_last):
    """224b: bars are front-adjusted (DIVIDEND_TYPE='front') so the latest bar SHOULD equal
    the real price. If the front-adjusted latest price diverges from the RAW live price
    (get_full_tick lastPrice) by more than price_stale_pct, the local front-adjust series is
    STALE after a recent ex-rights (e.g. 002396 front=34.2 vs real ~31.6) -> the fix is to
    RE-DOWNLOAD that symbol's history so QMT recomputes the adjustment (not to block orders).
    Re-downloads once/day (throttled), returns True so the caller SKIPS trading it this scan
    (next scan uses refreshed, correct data). Gated by price_stale_guard (default on)."""
    if BACKTEST or not front_last or front_last <= 0:
        return False
    if not bool(drv.cfg.p("price_stale_guard", True)):
        return False
    try:
        ft = _g("get_full_tick")
        if ft is None:
            return False
        raw = float((ft([code]).get(code) or {}).get("lastPrice", 0.0) or 0.0)
        if raw <= 0:
            return False
        dev = abs(float(front_last) - raw) / raw
        if dev <= float(drv.cfg.p("price_stale_pct", 0.05)):
            return False
        day = time.strftime("%Y%m%d")
        if getattr(drv, "_redl_day_date", "") != day:
            drv._redl_day = set(); drv._redl_day_date = day
        if code not in drv._redl_day:
            drv._redl_day.add(code)
            try:
                _ensure_history(ctx, [code], PERIOD_MAIN, DATA_MAX_BACKDAYS)
                _ensure_history(ctx, [code], PERIOD_D1, 2600)
            except Exception as e:
                _log("stale re-download FAIL %s" % code, repr(e))
            _log("PRICE STALE -> re-download %s" % code,
                 {"front": round(float(front_last), 3), "raw": round(raw, 3),
                  "dev": round(dev, 4), "hint": "front-adjust stale after ex-rights"})
        return True                                        # skip trading this scan (data unreliable)
    except Exception:
        return False


def _prev_close_of(ctx, drv, code):
    """Prior trading-day close for `code` (cached). Ensures the cache is warm for
    this symbol, then returns it (0.0 if unavailable)."""
    try:
        day = time.strftime("%Y%m%d")
        if code not in (drv.prev_close or {}):
            _refresh_prev_close(ctx, drv, [code], day)
        return float((drv.prev_close or {}).get(code, 0.0) or 0.0)
    except Exception:
        return 0.0


def _place_limit(ctx, accid, side, code, price, qty, cfg, full_close=False, is_chase_requote=False):
    """One LIMIT order (prType=11) at the exact price (no slicing -> single order to
    chase). Returns (order_id, price, ok)."""
    f = _g("passorder")
    qty = normalize_order_qty(code, side, qty, full_close=full_close)
    if f is None or not accid or qty <= 0 or price is None or price <= 0:
        return (None, price, False)
    if _instance_stale():
        _log("limit BLOCKED (stale instance) %s %s" % (side, code), {"qty": qty})
        return (None, price, False)
    if not is_chase_requote:
        _PROTECTIONS.sync_limits(cfg)
        p_ok, p_reason = _PROTECTIONS.allow_order(side, code)
        if not p_ok:
            _log("limit BLOCKED (%s) %s %s" % (p_reason, side, code), {"qty": qty, "px": price})
            return (None, price, False)
    _COMPLIANCE.sync_limits(cfg)
    allowed, block_reason = _COMPLIANCE.allow_order(
        side, code, price, qty, is_chase_requote=is_chase_requote)
    if not allowed:
        _log("limit BLOCKED (%s) %s %s" % (block_reason, side, code), {"qty": qty, "px": price})
        return (None, price, False)
    op = _optype(ctx, side, code, cfg, False)
    px = round(float(price), 2)
    ok = True
    try:
        rv = f(op, 1101, accid, code, PRTYPE_FIX, px, int(qty), "XBY", 1, ctx)
        if not _passorder_rv_ok(rv):
            ok = False
            _log("limit order REJECTED %s %s" % (side, code), {"ret": repr(rv), "qty": qty})
        else:
            _COMPLIANCE.record_order()
    except Exception as e:
        ok = False
        _log("limit order FAIL %s %s" % (side, code), repr(e))
    oid = None
    if ok:
        g = _g("get_last_order_id")
        if g is not None:
            try:
                oid = g(accid, _acct_ty(), "order", "XBY")
            except Exception as e:
                _log("get_last_order_id FAIL", repr(e))
        oid = str(oid) if oid not in (None, "", 0, "0") else None
    return (oid, px, ok)


def _order_status(accid, oid):
    """(status:int|None, traded:int, avg_px:float) for one broker order id."""
    g = _g("get_value_by_order_id")
    if g is None or not oid:
        return (None, 0, 0.0)
    try:
        o = g(oid, accid, _acct_ty(), "order")
    except Exception as e:
        _log("order status FAIL %s" % oid, repr(e)); return (None, 0, 0.0)
    if not o:
        return (None, 0, 0.0)
    try:
        st = int(_attr(o, _ORD_STATUS, 0) or 0)
        tr = int(_attr(o, _ORD_TRADED, 0) or 0)
        ap = float(_attr(o, _ORD_AVGPX, 0.0, ok=_price_ok) or 0.0)
        return (st, tr, ap)
    except Exception:
        return (None, 0, 0.0)


def _cancel_order(ctx, accid, oid):
    """Cancel one broker order (best-effort) and record compliance counter."""
    f = _g("cancel")
    if f is None or not oid:
        return False
    try:
        f(oid, accid, _acct_ty(), ctx)
        _COMPLIANCE.record_cancel()
        return True
    except Exception as e:
        _log("cancel FAIL %s" % oid, repr(e)); return False


def _cancel_all_open_orders(drv, ctx, accid):
    """Emergency cancel-all: cancels tracked chase orders plus any pending broker orders."""
    canceled = 0
    seen = set()
    if drv is not None and getattr(drv, "_chases", None):
        for ref in list(drv._chases):
            oid = (drv._chases.get(ref) or {}).get("order_id")
            if oid and str(oid) not in seen:
                seen.add(str(oid))
                if _cancel_order(ctx, accid, oid):
                    canceled += 1
        drv._chases.clear()
    gtd = _g("get_trade_detail_data")
    if gtd is not None and accid:
        try:
            rows = gtd(accid, _acct_ty(), "order") or []
            for o in rows:
                st = int(_attr(o, _ORD_STATUS, 0) or 0)
                if st in (48, 49, 50, 51, 52, 55):
                    oid = _attr(o, ("m_strOrderSysID", "order_sysid", "m_nOrderID"), "")
                    if oid and str(oid) not in seen:
                        seen.add(str(oid))
                        if _cancel_order(ctx, accid, str(oid)):
                            canceled += 1
        except Exception as e:
            _log("cancel_all query FAIL", repr(e))
    return canceled


# =====================================================================
# 8. DAILY-T STATE MACHINE  (1-minute SMC; decoupled from running/authz)
#   IDLE -> (bear CHoCH) ARMED -> (first bear BOS) SOLD(qty)
#        -> (bull CHoCH) DONE.  one round per stock per day.
# =====================================================================
DT_IDLE, DT_ARMED, DT_SOLD, DT_DONE = 0, 1, 2, 3


class DayTState:
    def __init__(self):
        self.state = DT_IDLE
        self.sold_qty = 0
        self.day = ""
        self.dt_emitted = 0          # how many of today's strategy events already acted on
        self.cancel_buyback = False  # a main-strategy SELL fired -> skip the buy-back

    def reset_for_day(self, day):
        if self.day != day:
            self.day = day
            self.state = DT_IDLE
            self.sold_qty = 0
            self.dt_emitted = 0
            self.cancel_buyback = False


# =====================================================================
# 9. DRIVER
# =====================================================================
class Driver:
    def __init__(self):
        global _LOG_COMM
        self.comm = Comm(SERVER_IP, SERVER_PORT, SERVER_ACCT, TRADING_PWD, ACCESS_KEY)
        _LOG_COMM = self.comm   # enable _log -> server forwarding
        self.cfg = Config()
        self.registered = False
        self.last_hb = 0.0
        self.last_pos_push = 0.0       # throttle positions/account push (~1/min)
        self.prev_close = {}           # symbol -> prior trading-day close (day-P&L base)
        self.prev_close_day = ""       # the date prev_close was cached for
        self.last_h1_bar = None        # de-dupe entry scan per H1 bar
        self.last_1m_bar = {}          # de-dupe daily-T per symbol per 1m bar
        self.dayt = {}                 # symbol -> DayTState
        self.sector_cache = {}         # code -> industry name
        self._dumped = set()           # symbols already structure-dumped this session (debug)
        self.selftest_done = False
        self.mtf_timed = False
        self.diag_done = False         # one-time 1D/1H/1M CHoCH/BOS diagnostic
        self.hist_done = False         # one-time history download (live/sim mode)
        self.data_ready = False        # local 60m history warm enough to scan/analyze;
                                       # while False (fresh machine warming / limited
                                       # data permission) the client FOLLOWS the server's
                                       # analysis-source instead of scanning locally.
        self.last_follow_bar = 0       # last analysis-source bar already mirrored (dedup)
        self.dl_failed = False         # self-download has failed/stalled -> follow allowed.
                                       # Priority is ALWAYS self-download first; follow only
                                       # kicks in once this is True (download can't warm 60m).
        self.warm_have_prev = -1       # last observed 60m depth (progress tracking)
        self.warm_stalls = 0           # consecutive retries with no 60m depth progress
        self.ipo_done_day = None       # yyyymmdd of the last auto-IPO run (once/day)
        self._star_sold = set()        # codes half-sold by the shooting-star rule today
        self._exit_pending = {}        # 222: code -> {reason,bar_time,price,sl} structural exit
                                       # seen on the forming bar, awaiting bar-close confirmation
        self._star_sold_day = None     # day of the current _star_sold set
        self.fills_done = False         # one-time broker-fill history backfill (live)
        self._reported_fills = set()    # order_refs of broker fills posted this session (dedup)
        self._pending_sells = {}        # symbol -> {ts,retries} for safe unfilled-sell retry
        self._chases = {}               # chase_ref -> active price-chase order state
        # ---- 220 plan tasks: pending buy/sell waiting on a price/structure condition.
        # plan_id -> plan dict (kind dfvg/hfvg/ma50/manual_confirm/price/star_sell). Polled
        # by _advance_plans, persisted to junzhi_plans.json, mirrored to the server /plans
        # endpoint (WEB shows them under positions, grouped by account; user can add price-trigger /
        # cancel / confirm). Poll-based (not resting a limit) so the extra cancel conditions
        # -- new-high-without-pullback, signal-day shooting star -- are enforced each tick.
        self._plans = {}
        self._plans_loaded = False
        self._plan_seq = 0              # monotonic plan id within a session
        # ---- pre-market / deferred-auction state (see section 13) ----
        self._deferred_entries = []     # post-close BUY signals -> next-day auction
        self._deferred_exits = []       # post-close stop-loss SELLs -> next-day 09:15 limit-down
        self._auction_orders = {}       # ref -> resting auction order awaiting the 09:30 decision
        self._fvg_watch = {}            # code -> {top,qty,sl,note} post-open FVG-pullback buy
        self._swap_pending = {}         # weight-swap: code -> {entry,sl,weight,ts} awaiting freed cash
        self._sysmanaged = {}           # code -> bool: strategy(system)-held vs manual (positions UI)
        # ---- strategy round ownership (see section 14) ----
        # code -> {round_id, opened_ms, last_ms, sysids:[...], closed:bool, closed_ms}.
        # A code is OWNED (= a strategy trade) from the moment the strategy places/fills
        # a BUY until the broker position fully closes (volume->0). Manual add/reduce in
        # between does NOT change ownership. Persisted to disk + reported to the server so
        # the system/manual classification (and default auto stop-loss) survives restarts
        # and is correct even when the limited-window replay shows flat.
        self._owned = {}
        self._round_seq = 0             # monotonic round id within a session
        self._owned_loaded = False
        self._redl_day = set()          # 224b: symbols re-downloaded today (stale front-adjust)
        self._redl_day_date = ""        # date of the current _redl_day set
        self._final_main_day = None     # 224: 14:54 MAIN-BOARD final scan done for this day
        self._final_scan_day = None     # 15:00 forced final scan (afterhours) done for this day
        self._afterhours_entries = []   # STAR/ChiNext closing BUYS -> 15:05 fixed-price @ close
        self._afterhours_exits = []     # STAR/ChiNext closing SELLS -> 15:05 fixed-price @ close
        self._afterhours_day = None     # 15:05 after-hours batch submitted for this day
        self._auction_open_day = None   # 09:15 guaranteed-fill batch done for this day
        self._auction_price_day = None  # 09:24 priced-buy batch done for this day
        self._auction_decide_day = None # 09:30 resolve done for this day

    # ---- self test (egress + fields), runs once -------------------
    def self_test(self, ctx):
        _log("ENV python", sys.version)
        _log("ENV cwd", os.getcwd())
        _log("ENV has requests", "requests" in sys.modules or _try_import("requests"))
        _log("ENV has numpy", _try_import("numpy"))
        # HTTP egress: raw socket + register round-trip
        host = self.comm.host
        port = self.comm.port
        # diag: show the EXACT parsed host/port (reveals stray quotes/chars if any)
        _log("ENV server target", {"SERVER_IP_raw": repr(SERVER_IP), "SERVER_PORT_raw": repr(SERVER_PORT),
                                   "parsed_host": repr(host), "parsed_port": port, "base": self.comm.base})
        try:
            s = socket.create_connection((host, port), timeout=4); s.close()
            _log("HTTP socket connect", "OK %s:%d" % (host, port))
        except Exception as e:
            _log("HTTP socket connect", "FAIL %r (junzhi may block sockets)" % (e,))
        data = self.comm.register(host_info="junzhi-selftest")
        if data:
            self.registered = True
            self.cfg.load_from_dto(data.get("config"))
            self.cfg.authorized = bool(data.get("authorized"))
            _log("REGISTER ok", {"client_id": self.comm.client_id,
                                 "authorized": data.get("authorized"),
                                 "running": self.cfg.running,
                                 "config_version": data.get("config_version")})
        else:
            _log("REGISTER FAIL", self.comm.last_error)
        # BACKTEST: register the pool with JunZhi so the backtest engine prepares
        # (downloads) those symbols' bars; without set_universe non-main-chart
        # stocks may have no data during replay.
        if BACKTEST:
            try:
                _src = "pool"
                uni = self.cfg.pool_symbols()
                if not uni:
                    uni = _real_held_symbols(ctx); _src = "real_holdings"
                if not uni:
                    uni = list(BACKTEST_POOL); _src = "fixed_pool"
                if uni:
                    ctx.set_universe(uni)
                _log("BT set_universe", {"n": len(uni), "src": _src})
            except Exception as e:
                _log("set_universe FAIL", repr(e))
        # account / position field dump
        if JUNZHI_ACCID:
            f = _g("get_trade_detail_data")
            if f:
                try:
                    acc = f(JUNZHI_ACCID, _ACCT_TYPE, "ACCOUNT")
                    if acc:
                        _log("ACCOUNT m_ fields", [a for a in dir(acc[0]) if a.startswith("m_")])
                        # value dump: pick the right CREDIT total-asset field
                        cand = ("m_dBalance", "m_dAssetBalance", "m_dAssureAsset",
                                "m_dNav", "m_dNetValue", "m_dStockValue",
                                "m_dInstrumentValue", "m_dAvailable",
                                "m_dEnableBailBalance", "m_dPurchasingPower",
                                "m_dFinEnbuyBalance", "m_dAssureEnbuyBalance",
                                "m_dFinEnableQuota", "m_dFinMaxQuota", "m_dFinUsedQuota",
                                "m_dPositionProfit")
                        _log("ACCOUNT values",
                             dict((n, _attr(acc[0], (n,), None)) for n in cand))
                        _log("ACCOUNT parsed", query_account(JUNZHI_ACCID))
                except Exception as e:
                    _log("ACCOUNT dump FAIL", repr(e))
                try:
                    pos = f(JUNZHI_ACCID, _ACCT_TYPE, "POSITION")
                    _log("POSITION count", len(pos) if pos else 0)
                    if pos:
                        _log("POSITION m_ fields", [a for a in dir(pos[0]) if a.startswith("m_")])
                        pcand = ("m_strInstrumentID", "m_strExchangeID",
                                 "m_nVolume", "m_nCanUseVolume", "m_nYesterdayVolume",
                                 "m_dAvgOpenPrice", "m_dOpenPrice", "m_dLastPrice",
                                 "m_dMarketValue", "m_dPositionProfit", "m_dProfitRate")
                        _log("POSITION[0] values",
                             dict((n, _attr(pos[0], (n,), None)) for n in pcand))
                        _log("POSITION parsed", query_positions(JUNZHI_ACCID))
                except Exception as e:
                    _log("POSITION dump FAIL", repr(e))
        else:
            _log("JUNZHI_ACCID empty", "skip account/position/orders (scan+report only)")
        self.selftest_done = True
        _flush_logs()   # ship self-test dump to server for remote inspection

    # ---- universe -------------------------------------------------
    def get_universe(self, ctx, held_symbols=None):
        # Universe = CANDIDATE pool (to discover NEW entries) UNION current holdings
        # (so held names always get their exit signals). This lets BOTH backtest and
        # live hold MULTIPLE positions concurrently -- scanning only held names would
        # forever block new entries (max 1 position). Candidate pool source:
        #   BACKTEST -> fixed BACKTEST_POOL; LIVE -> configured pool_symbols().
        held = [h for h in (held_symbols or []) if h]
        if BACKTEST:
            cand = list(BACKTEST_POOL)
        else:
            cand = list(self.cfg.pool_symbols() or [])
        if cand:
            uni = list(cand)
            for h in held:                       # union held (exit coverage)
                if h not in uni:
                    uni.append(h)
            return uni
        # ---- LIVE with NO configured pool (degenerate) ----
        # Without a candidate pool we can only manage existing holdings (no new-name
        # discovery) unless full-market scan is explicitly enabled. Configure a stock
        # pool on the server to let live open new concurrent positions.
        if held:
            _log("get_universe", "no pool -> scan held only (%d); set a pool to "
                 "discover new entries" % len(held))
            return held
        if not SCAN_FULL_MARKET:
            _log("get_universe", "no pool, no holdings -> skip scan "
                 "(set a stock pool, or SCAN_FULL_MARKET=True)")
            return []
        try:
            return list(ctx.get_stock_list_in_sector(ALL_A_SECTOR))
        except Exception as e:
            _log("get_universe FAIL", repr(e))
            return []

    # ---- market index gate (Shanghai Composite) ------------------
    def market_status(self, ctx):
        """Market gate (Shanghai Composite): D1 swing bull/bear + 60m buyable
        (latest 60m swing event is bull CHoCH OR bull BOS). Returns current
        flags + state-change histories (record / banner / gating), or None."""
        fields = ["open", "high", "low", "close", "volume"]
        md1 = md_ex(ctx, fields, [MARKET_INDEX], PERIOD_D1, D1_BARS).get(MARKET_INDEX, {})
        mh = md_ex(ctx, fields, [MARKET_INDEX], PERIOD_MAIN, MAIN_BARS).get(MARKET_INDEX, {})
        d1b = ohlc_bars(md1); hb = ohlc_bars(mh)
        if len(d1b) < 60 or len(hb) < 60:
            return None
        d1_changes, d1_bull = extract_d1_states(self.cfg, d1b, md1.get("time", []))
        # 60m buyable = internal trend is bull (last 60m internal CHoCH/BOS is
        # bullish). Same INTERNAL scale as the direction + main signal, so it
        # tracks the 60m bull/bear CHoCH the chart shows (swing was too coarse).
        sl = int(self.cfg.p("swing_length", 50)); il = int(self.cfg.p("internal_length", 5))
        fc = bool(self.cfg.p("filter_conf", False))
        eng = SMCEngine(length=sl, internal_length=il, high_precision=False, filter_conf=fc)
        warmup_n = max(sl * 2, 60)
        times = mh.get("time", [])
        cur = False; buy_changes = []
        for i, (o, h, l, c) in enumerate(hb):
            if i < warmup_n:
                eng.warmup_bar(o, h, l, c, i)
                if i == warmup_n - 1:
                    eng.finish_warmup()
            else:
                eng.update(o, h, l, c, i)
            b = (eng.itrend == 1)               # internal bull -> buyable
            if b != cur:
                cur = b
                rt = _coerce_bartime(times[i]) if i < len(times) else i
                buy_changes.append({"time": rt, "date": _date_of(rt), "price": c,
                                    "state": "buyable" if b else "wait"})
        if not BACKTEST:
            _log("MARKET gate %s" % MARKET_INDEX,
                 {"d1_bull": d1_bull, "buyable": cur, "d1_flips": len(d1_changes),
                  "buy_flips": len(buy_changes), "d1_bars": len(d1b), "h_bars": len(hb),
                  "last_price": hb[-1][3]})
        return {"d1_bull": d1_bull, "buyable": cur, "last_price": hb[-1][3],
                "d1_changes": d1_changes, "buy_changes": buy_changes}

    # ---- entry evaluation for one symbol --------------------------
    def analyze_symbol(self, code, has_long, md1, mh1, mm, mkt=None, broker_cost=0.0):
        """Pure analysis from pre-fetched batch md_ex records (no I/O here).
        Direction = daily(1D) SMC; main signal/timeline = hourly(1H) strategy
        replay; entry gated by D1-bull state + market buyable + ATR(H1) + M15.
        Returns {"direction_ok","entry","timeline","d1_states"} or None."""
        emaf = int(self.cfg.p("ema_fast", 21))
        emam = int(self.cfg.p("ema_mid", 55))
        emas = int(self.cfg.p("ema_slow", 144))
        atr_p = int(self.cfg.p("atr_period", 14))
        atr_lo = float(self.cfg.p("atr_ratio_min", 0.003))
        atr_hi = float(self.cfg.p("atr_ratio_max", 0.06))
        m15_required = bool(self.cfg.p("m15_confirm_required", False))
        fc = bool(self.cfg.p("filter_conf", False))
        slen = int(self.cfg.p("swing_length", 50)); ilen = int(self.cfg.p("internal_length", 5))

        d1_bars = ohlc_bars(md1)
        h1_bars = ohlc_bars(mh1)
        h1_times = mh1.get("time", [])
        d1_times = md1.get("time", [])
        warmup_n = max(slen * 2, 60)
        if len(h1_bars) < warmup_n + 10 or len(d1_bars) < emas + 2:
            return None

        # D1 SWING state: bull = last daily swing event is bull CHoCH/BOS.
        # Only 1H signals while D1 is bull count as real buys. State flips are
        # reported too (-> bull/bear state rows in signal history).
        d1_changes, d1_bull = extract_d1_states(self.cfg, d1_bars, d1_times)

        # Daily 20MA-bull map (date -> close>20MA) for the ICT condition-B "price
        # above the daily 20-day line" filter (evaluated inside run_symbol_strategy,
        # which only has the 1H bars). Cheap; mirrors the dma_bull_by_date pattern.
        _d1c0 = [b[3] for b in d1_bars]
        _d1ma = int(self.cfg.p("ict_ma_daily", 20))
        d1_ma20 = {}
        if len(_d1c0) >= _d1ma:
            for _i in range(_d1ma - 1, len(_d1c0)):
                _ma = sum(_d1c0[_i - _d1ma + 1:_i + 1]) / float(_d1ma)
                _dt = _date_of(_coerce_bartime(d1_times[_i])) if _i < len(d1_times) else 0
                d1_ma20[_dt] = (_d1c0[_i] > _ma)

        # H1 strategy replay -> full action timeline + last-bar actionable intents
        # broker_cost (real avg cost) drives MANUAL-position takeover for the user's
        # own buys that the strategy never opened. 0 for non-held / unknown -> no-op.
        # owned = an ACTIVE strategy round for this stock (a strategy trade recorded via
        # real order/fill, persisted across the round). Authoritative system/manual
        # source -> drives default auto stop-loss even when the replay shows flat.
        owned = _is_owned(self, code)
        timeline, last_intents, strat_held = run_symbol_strategy(self.cfg, code, h1_bars, h1_times,
                                                     self.cfg.pool_entry(code), broker_cost,
                                                     d1_ma20=d1_ma20, owned=owned)
        # system-managed = strategy round owns it (recorded order this round) OR the
        # replay still holds it. Either way -> full auto stop management; broker holds
        # but neither owns nor replay-held = a genuinely MANUAL buy.
        system_managed = bool(owned or (broker_cost > 0 and strat_held))

        # Report the FULL strategy timeline (entry/add/trail_stop/stop_loss/close)
        # so the COMPLETE signal evolution is visible in the history. Bear-state
        # (ignored) signals are NOT dropped here -> the Web greys them via the D1
        # bull/bear state rows (signals that shouldn't be acted on). The actual
        # real-buy decision (entry_sig below) stays gated by D1-bull + buyable.
        # ---- entry risk gates: ALL account-level ONLY (221: per-stock pool overrides
        # REMOVED for the MA/D1 gates too). Each gate is now a SINGLE toggle in the WEB
        # "resources & risk" page; the stock pool no longer carries per-name gate switches.
        pe = self.cfg.pool_entry(code)
        g_stock = bool(self.cfg.p("gate_stock_d1", False))     # stock D1 direction gate (default OFF)
        g_mkt_d1 = bool(self.cfg.p("gate_mkt_d1", True))       # market(000001) D1 direction gate
        g_mkt_buy = bool(self.cfg.p("gate_mkt_buyable", True)) # market 60m buyable gate
        g_ma = bool(self.cfg.p("gate_ma", True))               # 60m MA_fast > MA_slow gate (default ON)
        ma_fast = int(self.cfg.p("ma_fast", 5)); ma_slow = int(self.cfg.p("ma_slow", 60))
        g_dma = bool(self.cfg.p("gate_daily_ma", True))        # daily MA_fast >= MA_slow gate (default ON)
        dma_fast = int(self.cfg.p("daily_ma_fast", 5)); dma_slow = int(self.cfg.p("daily_ma_slow", 200))
        mkt_d1_bull = (mkt is None) or bool(mkt.get("d1_bull"))
        mkt_buyable = (mkt is None) or bool(mkt.get("buyable"))
        h1_closes = [b[3] for b in h1_bars]
        ma_ok = True
        if g_ma:
            ma_ok = (len(h1_closes) >= ma_slow
                     and sum(h1_closes[-ma_fast:]) / ma_fast
                         > sum(h1_closes[-ma_slow:]) / ma_slow)
        # daily MA gate: don't trade when D1 MA_fast < MA_slow. Insufficient daily
        # history -> condition undefined -> not blocked. Also tag theoretical
        # timeline entries on bearish-MA days so the Web greys them (reuse MA shade).
        d1_closes = [b[3] for b in d1_bars]
        dma_ok = True
        dma_bull_by_date = {}
        if g_dma and len(d1_closes) >= dma_slow:
            f = float(dma_fast); s = float(dma_slow)
            maf = sum(d1_closes[-dma_fast:]) / f
            mas = sum(d1_closes[-dma_slow:]) / s
            dma_ok = maf >= mas
            for i in range(dma_slow - 1, len(d1_closes)):
                mfi = sum(d1_closes[i - dma_fast + 1:i + 1]) / f
                msi = sum(d1_closes[i - dma_slow + 1:i + 1]) / s
                dt = _date_of(_coerce_bartime(d1_times[i])) if i < len(d1_times) else 0
                dma_bull_by_date[dt] = (mfi >= msi)
            for it in timeline:
                if it.get("act") == "enter":
                    if dma_bull_by_date.get(_date_of(it.get("time", 0)), True) is False:
                        it["dma_blocked"] = True       # daily-MA block (own Web shade)
        relax = BACKTEST and BACKTEST_RELAX_GATES         # backtest: validate pipeline w/o gates
        gates_ok = relax or ((not g_stock or d1_bull) and (not g_mkt_d1 or mkt_d1_bull)
                    and (not g_mkt_buy or mkt_buyable) and ma_ok and dma_ok)
        entry_sig = None
        enter_it = None
        block_it = None
        for it in last_intents:
            if it.get("act") == "enter":
                enter_it = it
            elif it.get("act") == "enter_block":
                block_it = it
        block = ""                                    # why a last-bar enter was rejected
        if enter_it is not None:
            if not gates_ok:
                block = "gate:%s%s%s%s%s" % (
                    "" if (not g_stock or d1_bull) else "d1 ",
                    "" if (not g_mkt_d1 or mkt_d1_bull) else "mktd1 ",
                    "" if (not g_mkt_buy or mkt_buyable) else "buy ",
                    "" if ma_ok else "ma ", "" if dma_ok else "dma ")
            else:
                H = mh1.get("high", []); L = mh1.get("low", []); C = mh1.get("close", [])
                a = atr(H, L, C, atr_p) if (H and L and C) else 0.0
                price = h1_bars[-1][3]
                atr_ok = a > 0 and price > 0 and atr_lo <= (a / price) <= atr_hi
                m15_ok = True
                if m15_required and not BACKTEST:     # backtest: 15m unreliable -> skip M15
                    m15_bars = ohlc_bars(mm)
                    if len(m15_bars) >= 60:           # only enforce when 15m data exists
                        m15_ok = self._m15_confirm(m15_bars)
                if not atr_ok:
                    block = "atr"
                elif not m15_ok:
                    block = "m15"
                else:
                    tp = enter_it.get("tp") if (pe and pe.get("auto_tp")) else None
                    # preserve the actual buy METHOD for display: swing CHoCH /
                    # first BOS / trend-line break / HTF swing overlay (case 1/2/3),
                    # or the ICT price-action buys (ict_ob_mss / ict_ma_mss).
                    _r0 = str(enter_it.get("reason") or "")
                    if _r0.startswith("ict_"):
                        _em = _r0                       # ICT reason passed through as-is
                    elif _r0 == "swing_choch":
                        _em = "swing_choch"
                    else:
                        _em = {1: "first_bos", 2: "trend_break",
                               3: "htf_swing"}.get(enter_it.get("case"), "entry")
                    entry_sig = {"symbol": code, "side": "buy", "entry": enter_it.get("entry"),
                                 "sl": enter_it.get("sl"), "tp": tp, "atr": a, "reason": _em,
                                 # decision #8 entry-price metadata for the executor
                                 "suspect": bool(enter_it.get("suspect")),
                                 "mss_hi": enter_it.get("mss_hi"),
                                 "mss_lo": enter_it.get("mss_lo"),
                                 "mss_mid": enter_it.get("mss_mid"),
                                 # multi-confluence -> pre-market auction skips the 2% cap
                                 "confluence": bool(enter_it.get("confluence"))}
                    # 220 tiered-entry decision: a 5-day-high breakout is layered by FVG
                    # availability (daily FVG full-wait / 1H FVG 1/3+2/3 / MA50 1/2+1/2),
                    # the remainder waits (as a PLAN) for a pullback to the FVG mid / MA50.
                    # A 52-week high must wait for an FVG; with none it needs manual confirm.
                    # enter_it carries the 1H FVG + MA50 (from the replay); the daily FVG +
                    # 5d/52w flags are computed here (daily bars available).
                    _epx = float(enter_it.get("entry") or price)
                    _hf = None
                    if enter_it.get("hfvg_top") and enter_it.get("hfvg_btm"):
                        _hf = (float(enter_it["hfvg_top"]), float(enter_it["hfvg_btm"]))
                    _df = _day_bull_fvg_below(d1_bars, d1_times, _epx)
                    _tp = _tier_plan(self.cfg, _epx, d1_bars, _df, _hf, enter_it.get("ma50"))
                    if _tp is not None:
                        entry_sig["plan_kind"] = _tp["kind"]
                        entry_sig["tier_now"] = _tp["tier_now"]
                        entry_sig["wait_target"] = _tp["target"]
                        entry_sig["wait_stop"] = _tp["stop"]
                        entry_sig["fvg_source"] = _tp["fvg_source"]
                        entry_sig["is_52w_high"] = _tp["is_52w"]
                        entry_sig["cancel_star"] = _tp["cancel_star"]
                        entry_sig["manual_confirm"] = (_tp["kind"] == "manual_confirm")
                        entry_sig["signal_high"] = round(_epx, 3)
        elif block_it is not None:
            block = block_it.get("reason", "")            # EMA/trend/RR filtered would-be entry
        # M15 block: tag the current-bar entry so the Web greys it (own shade).
        # M15 is a current-bar confirmation -> only the latest entry is taggable
        # (historical 15m isn't available to back-tag earlier entries).
        if block == "m15":
            for it in reversed(timeline):
                if it.get("act") == "enter":
                    it["m15_blocked"] = True
                    break
        # actionable last-bar SELL/ADD intents (close family + add) for real
        # execution; entries go via entry_sig (gated). trail_stop = stop adjust
        # only (no fill) -> excluded.
        exits = [it for it in last_intents if it.get("act") in ("close", "add")]
        # 222: structural (price-action) exits must be confirmed by the bar CLOSE, not the
        # still-forming live bar (avoid a false-breakout wick faking a reversal exit).
        exits = self._confirm_struct_exits(code, exits, timeline, h1_times)
        _ei = enter_it or block_it
        return {"direction_ok": d1_bull, "entry": entry_sig, "timeline": timeline,
                "d1_states": d1_changes, "exits": exits, "gates_ok": gates_ok,
                "raw_enter": _ei is not None, "block": block,
                "raw_px": (_ei.get("entry") or _ei.get("price")) if _ei is not None else None}

    def _confirm_struct_exits(self, code, exits, timeline, times):
        """222 close-confirmation for STRUCTURAL exits (bear CHoCH/BOS reversal:
        rev_choch / rev_bos / ict_bear_exit / swing_exit). In live, handlebar runs on the
        still-FORMING bar, so a structural break can be an intrabar FALSE breakout that
        recovers by the close. So: do NOT sell on the forming-bar break -- remember it and
        wait for that bar to CLOSE; only sell if the engine, replaying the now-CLOSED bar,
        STILL emits the structural break (a fake-out wick that recovered leaves no event on
        the closed bar). Price/level stops (sl_hit/atr_stop/tp_hit/ma_stop/trend_line_stop/
        *_takeover_stop) and 'add' pass through immediately. Backtest replays closed bars
        (every bar is confirmed) -> no-op. Gated by struct_exit_confirm (default on)."""
        if BACKTEST or not bool(self.cfg.p("struct_exit_confirm", STRUCT_EXIT_CONFIRM)):
            return exits
        cur_bt = int(times[-1]) if times else 0            # forming (last) bar time
        last_idx = len(times) - 1
        keep = []
        struct_now = None
        for it in exits:
            if it.get("act") == "close" and it.get("reason") in STRUCT_EXIT_REASONS:
                struct_now = it                            # structural break on the FORMING bar
            else:
                keep.append(it)                            # price stop / add -> act immediately
        if struct_now is not None:
            # forming-bar structural break -> defer; (re)arm the pending, sell nothing yet.
            pend = self._exit_pending.get(code)
            if pend is None or pend.get("bar_time") != cur_bt:
                self._exit_pending[code] = {"reason": struct_now.get("reason"), "bar_time": cur_bt,
                                            "price": struct_now.get("price"), "sl": struct_now.get("sl")}
            return keep
        # no structural break on the forming bar this scan
        pend = self._exit_pending.get(code)
        if pend is not None and cur_bt != pend.get("bar_time"):
            # a NEW bar formed since the break -> the signal bar has CLOSED. Confirm only if
            # the engine still emits a structural break on the just-closed bar (index last-1).
            conf = next((t for t in (timeline or [])
                         if t.get("act") == "close" and t.get("reason") in STRUCT_EXIT_REASONS
                         and t.get("bar_index") == last_idx - 1), None)
            self._exit_pending.pop(code, None)
            if conf is not None:
                keep.append({"act": "close", "symbol": code,
                             "reason": conf.get("reason") or pend.get("reason"),
                             "price": conf.get("price") or pend.get("price"),
                             "sl": conf.get("sl") if conf.get("sl") is not None else pend.get("sl"),
                             "qty_ratio": None, "confirmed": True})
        return keep

    # ---- pool candidate validation (server DeepSeek -> client tech filter) ----
    def validate_candidates(self, ctx, codes):
        """Technical pre-admission check for pool candidates the SERVER got from
        DeepSeek. Applies DAILY gates only (no intraday), used ONLY for stock
        SELECTION (not the entry/trade logic):
          1. D1 'early-uptrend' structure: a bull CHoCH has occurred but NO bull
             BOS has fired after it yet (trend reversal confirmed, continuation
             breakout not yet -> not chasing). Computed on the INTERNAL scale
             (same events diag_smc dumps), mirroring the strategy's
             L_await_first_bos window.
          2. daily MA_fast>=MA_slow (MA5>MA200).
        Fetches D1 bars then computes. Returns one dict per code:
          {symbol, pass, d1_bull, d1_choch_pending, ma_ok, ma_fast, ma_slow,
           bars, reason}
        Does NOT mutate the pool -- the server decides what to admit."""
        out = []
        codes = [c for c in (codes or []) if c]
        if not codes:
            return out
        # require D1 bull CHoCH pending (CHoCH done, BOS not yet) -- selection gate
        want_dir = bool(self.cfg.p("pool_validate_d1_dir", True))
        want_ma = bool(self.cfg.p("pool_validate_daily_ma", True))  # require MA_fast>=MA_slow
        dma_fast = int(self.cfg.p("daily_ma_fast", 5))
        dma_slow = int(self.cfg.p("daily_ma_slow", 200))
        fields = ["open", "high", "low", "close", "volume"]
        try:
            _ensure_history(ctx, codes, PERIOD_D1, 2600)            # deepen D1 (~7yr) once
        except Exception as e:
            _log("validate ensure_history FAIL", repr(e))
        try:
            d1_all = md_ex(ctx, fields, codes, PERIOD_D1, D1_BARS)
        except Exception as e:
            _log("validate md_ex FAIL", repr(e)); d1_all = {}
        for code in codes:
            rec = d1_all.get(code, {})
            bars = ohlc_bars(rec)
            times = rec.get("time", [])
            need = dma_slow + 2
            if len(bars) < need:
                out.append({"symbol": code, "pass": False, "d1_bull": None,
                            "ma_ok": None, "ma_fast": 0.0, "ma_slow": 0.0,
                            "bars": len(bars),
                            "reason": "insufficient_d1_bars(%d<%d)" % (len(bars), need)})
                continue
            closes = [b[3] for b in bars]
            maf = sum(closes[-dma_fast:]) / float(dma_fast)
            mas = sum(closes[-dma_slow:]) / float(dma_slow)
            ma_ok = (maf >= mas)
            d1_bull = None; d1_choch_pending = None
            # current-regime flags from the same D1 event replay (a bullish event
            # clears the bearish regime and vice-versa). Server applies the
            # configurable pool entry/exit rule combination on top of these.
            d1_bull_choch = None; d1_bull_bos = None
            d1_bear_choch = None; d1_bear_bos = None
            try:
                # INTERNAL-scale D1 events (same as diag_smc); replay the strategy's
                # await-first-BOS window: bull CHoCH sets pending, bull BOS / any
                # bearish reversal clears it. pending==True -> early uptrend.
                eng_d1, ev_d1 = build_engine(
                    bars, length=int(self.cfg.p("swing_length", 50)),
                    ilen=int(self.cfg.p("internal_length", 5)),
                    filter_conf=bool(self.cfg.p("filter_conf", False)),
                    high_precision=False)
                pending = False
                b_choch = False; b_bos = False; r_choch = False; r_bos = False
                for _idx, ev in ev_d1:
                    if ev.kind == EV_BULL_CHOCH:
                        pending = True
                        b_choch = True; r_choch = False; r_bos = False
                    elif ev.kind == EV_BULL_BOS:
                        pending = False
                        b_bos = True; r_choch = False; r_bos = False
                    elif ev.kind == EV_BEAR_CHOCH:
                        pending = False
                        r_choch = True; b_choch = False; b_bos = False
                    elif ev.kind == EV_BEAR_BOS:
                        pending = False
                        r_bos = True; b_choch = False; b_bos = False
                d1_choch_pending = pending
                d1_bull_choch = b_choch; d1_bull_bos = b_bos
                d1_bear_choch = r_choch; d1_bear_bos = r_bos
                d1_bull = (eng_d1.itrend == 1)
            except Exception as e:
                _log("validate d1_states FAIL %s" % code, repr(e))
            ok = True
            reasons = []
            if want_ma and not ma_ok:
                ok = False; reasons.append("ma_fast<ma_slow")
            if want_dir and (d1_choch_pending is not True):
                ok = False
                if d1_choch_pending is None:
                    reasons.append("d1_state_unknown")
                else:
                    reasons.append("d1_no_bull_choch_pending(bull=%s)" % d1_bull)
            try:
                _nm = stock_name(ctx, code)
            except Exception:
                _nm = ""
            out.append({"symbol": code, "pass": ok, "d1_bull": d1_bull,
                        "d1_choch_pending": d1_choch_pending,
                        "d1_bull_choch": d1_bull_choch, "d1_bull_bos": d1_bull_bos,
                        "d1_bear_choch": d1_bear_choch, "d1_bear_bos": d1_bear_bos,
                        "ma_ok": ma_ok, "ma_fast": round(maf, 4),
                        "ma_slow": round(mas, 4), "bars": len(bars),
                        "name": _nm,                              # client-resolved name (authoritative)
                        "reason": "ok" if ok else ",".join(reasons)})
        _log("validate_candidates", {"n": len(codes),
                                     "pass": sum(1 for r in out if r.get("pass"))})
        return out

    def diag_periods(self, ctx, code):
        """Probe which K-line periods JunZhi actually serves with depth.
        JunZhi/QMT typically stores 1m/5m/1d natively; 1h may be unsupported
        (resample needed). Downloads each candidate then reports bar counts so
        we pick the right intraday period for the 1H slot (or resample)."""
        fields = ["open", "high", "low", "close", "volume"]
        avail = {}
        for period in ("1m", "5m", "15m", "30m", "60m", "1h", "1d"):
            try:
                _ensure_history(ctx, [code], period, 120)
            except Exception:
                pass
            try:
                rec = md_ex(ctx, fields, [code], period, 500).get(code, {})
                avail[period] = len(ohlc_bars(rec))
            except Exception as e:
                avail[period] = "ERR:%r" % (e,)
        _log("DIAG periods %s" % code, avail)

    def diag_check_main(self, ctx, code):
        """Validate the resampled main period (60m) is REAL data: dump the last
        few 60m candles (time+OHLC) and cross-check the 60m last close against
        the 1m last close. JunZhi resamples 60m from stored 5m -> this proves
        the resample is sane before the strategy relies on it."""
        fields = ["open", "high", "low", "close", "volume"]
        rec = md_ex(ctx, fields, [code], PERIOD_MAIN, MAIN_BARS).get(code, {})
        o = rec.get("open", []); h = rec.get("high", []); l = rec.get("low", [])
        c = rec.get("close", []); t = rec.get("time", [])
        n = len(c)
        sample = []
        for i in range(max(0, n - 3), n):
            ti = _coerce_bartime(t[i]) if i < len(t) else 0
            sample.append("t=%s o=%.3f h=%.3f l=%.3f c=%.3f" % (ti, o[i], h[i], l[i], c[i]))
        m1 = md_ex(ctx, fields, [code], "1m", 5).get(code, {})
        m1c = m1.get("close", [])
        last_1m = m1c[-1] if m1c else None
        last_60 = c[-1] if c else None
        diff = (abs(last_60 - last_1m) if (last_60 is not None and last_1m is not None) else None)
        _log("DIAG check60m %s" % code,
             {"bars60m": n, "last60m_close": last_60, "last1m_close": last_1m,
              "close_diff": diff, "last3_60m": sample})

    def diag_trace(self, ctx, code):
        """Verification: dump `code` full 60m event timeline with REAL dates at
        BOTH scales -- internal(ilen, the scale the strategy TRADES on) and
        swing(length, the big structure usually labelled on charts). Lets the
        operator confirm e.g. an add fired on an internal BOS even when the
        chart's prominent label at that bar is a swing CHoCH."""
        fields = ["open", "high", "low", "close", "volume"]
        rec = md_ex(ctx, fields, [code], PERIOD_MAIN, MAIN_BARS).get(code, {})
        bars = ohlc_bars(rec)
        times = rec.get("time", [])
        if len(bars) < 60:
            _log("TRACE %s" % code, "insufficient bars=%d" % len(bars)); return
        slen = int(self.cfg.p("swing_length", 50)); ilen = int(self.cfg.p("internal_length", 5))
        fc = bool(self.cfg.p("filter_conf", False))
        for hp, tag in ((False, "internal"), (True, "swing")):
            eng = SMCEngine(length=slen, internal_length=ilen, high_precision=hp, filter_conf=fc)
            eng.finish_warmup()
            evl = []
            for i, (o, h, l, c) in enumerate(bars):
                for ev in eng.update(o, h, l, c, i):
                    rt = _coerce_bartime(times[i]) if i < len(times) else i
                    evl.append("%s %s @%.3f" % (rt, _EV_NAME.get(ev.kind, "?"), ev.level))
            _log("TRACE %s 60m %s" % (code, tag), {"events": len(evl), "all": evl[-80:]})

    def dump_structure(self, ctx, code):
        """DEBUG: dump the SWING structure of `code` for side-by-side check vs
        TradingView LuxAlgo SMC. Logs every swing pivot (HH/HL/LH/LL) and every
        swing CHoCH/BOS with readable bar times. Gated by config debug_dump_symbol
        (a code, or 'ALL'). Bars are the client's own 60m series (note: our 60m
        bars are 10:30-11:30 etc.; TV's are aligned to the hour -> a 30m phase
        shift -> pivots/structure may land on neighbouring bars)."""
        fields = ["open", "high", "low", "close", "volume"]
        rec = md_ex(ctx, fields, [code], PERIOD_MAIN, MAIN_BARS).get(code, {})
        bars = ohlc_bars(rec); times = rec.get("time", [])
        slen = int(self.cfg.p("swing_length", 50)); ilen = int(self.cfg.p("internal_length", 5))
        fc = bool(self.cfg.p("filter_conf", False))
        if len(bars) < max(slen, ilen) + 5:
            _log("DUMP %s" % code, "insufficient bars=%d" % len(bars)); return
        eng = SMCEngine(length=slen, internal_length=ilen, high_precision=True, filter_conf=fc)
        eng.finish_warmup()
        # engine is fed the bar INDEX as its time -> map a pivot's stored index
        # back to the real bar time for readable, TV-comparable stamps.
        def rt_of(idx):
            try:
                k = int(idx)
            except Exception:
                return idx
            return _coerce_bartime(times[k]) if 0 <= k < len(times) else k
        piv = []; evl = []
        last_hi_t = None; last_lo_t = None; last_hi_y = None; last_lo_y = None
        first = last = None
        for i, (o, h, l, c) in enumerate(bars):
            evs = eng.update(o, h, l, c, i)
            rt = _coerce_bartime(times[i]) if i < len(times) else i
            if first is None:
                first = rt
            last = rt
            if eng.swh_n >= 1 and eng.swh_t[0] != last_hi_t:        # new swing high pivot
                tag = "HH" if (last_hi_y is not None and eng.swh_y[0] > last_hi_y) else \
                      ("LH" if last_hi_y is not None else "H")
                piv.append("%s %s %.3f" % (_fmt_bt(rt_of(eng.swh_t[0])), tag, eng.swh_y[0]))
                last_hi_t = eng.swh_t[0]; last_hi_y = eng.swh_y[0]
            if eng.swl_n >= 1 and eng.swl_t[0] != last_lo_t:        # new swing low pivot
                tag = "LL" if (last_lo_y is not None and eng.swl_y[0] < last_lo_y) else \
                      ("HL" if last_lo_y is not None else "L")
                piv.append("%s %s %.3f" % (_fmt_bt(rt_of(eng.swl_t[0])), tag, eng.swl_y[0]))
                last_lo_t = eng.swl_t[0]; last_lo_y = eng.swl_y[0]
            for ev in evs:                                          # swing CHoCH/BOS (hp=True)
                evl.append("%s %s %.3f" % (_fmt_bt(rt), _EV_NAME.get(ev.kind, "?"), ev.level))
        _log("DUMP %s SWING len=%d bars=%d %s..%s" % (code, slen, len(bars),
             _fmt_bt(first), _fmt_bt(last)), {"pivots": len(piv), "events": len(evl)})
        # chunk so no single log value is oversized
        for j in range(0, len(piv), 25):
            _log("DUMP %s PIV %d" % (code, j), piv[j:j + 25])
        for j in range(0, len(evl), 25):
            _log("DUMP %s EVT %d" % (code, j), evl[j:j + 25])

    def diag_smc(self, ctx, code):
        """Read-only diagnostic: dump 1D/1H/1M CHoCH/BOS structure for `code`
        so the operator can verify the engine produces SMC signals on real
        JunZhi data. No gating, no orders."""
        fields = ["open", "high", "low", "close", "volume"]
        fc = bool(self.cfg.p("filter_conf", False))
        slen = int(self.cfg.p("swing_length", 50)); ilen = int(self.cfg.p("internal_length", 5))
        for period, count in ((PERIOD_D1, D1_BARS), (PERIOD_MAIN, MAIN_BARS), ("1m", 240)):
            rec = md_ex(ctx, fields, [code], period, count).get(code, {})
            bars = ohlc_bars(rec)
            if len(bars) < max(slen, ilen) + 5:
                _log("DIAG %s %s" % (code, period), "insufficient bars=%d" % len(bars))
                continue
            eng, all_ev = build_engine(bars, length=slen, ilen=ilen, filter_conf=fc,
                                       high_precision=HIGH_PRECISION)
            by = {}
            for _, ev in all_ev:
                nm = _EV_NAME.get(ev.kind, ev.kind)
                by[nm] = by.get(nm, 0) + 1
            tail = []
            for idx, ev in all_ev[-8:]:
                tail.append("%s/%s@bar%d lvl=%.3f" % (
                    _SCALE_NAME.get(ev.scale, "?"), _EV_NAME.get(ev.kind, "?"),
                    idx, ev.level))
            _log("DIAG %s %s" % (code, period),
                 {"bars": len(bars), "events": len(all_ev), "by_type": by,
                  "swing_trend": eng.trend, "internal_trend": eng.itrend,
                  "sw_choch_dir": eng.sw_choch_dir, "last_close": bars[-1][3],
                  "tail": tail})

    def _intent_signal(self, it, code, name):
        """Map a strategy intent -> /signals item (action-typed, follower-ready).
        action: entry/add/trail_stop/stop_loss/close. side: buy/sell/adjust.
        qty_ratio = intended per-stock account allocation (entry/add) so a thin
        follower can size proportionally to its own balance."""
        act = it.get("act")
        if act == "enter":
            action, side = "entry", "buy"
        elif act == "add":
            action, side = "add", "buy"
        elif act == "move_stop":
            action, side = "trail_stop", "adjust"
        elif act == "close":
            reason0 = it.get("reason")
            if reason0 == "tp_hit":
                action = "take_profit"                       # price-hit take-profit
            elif reason0 in ("trend_line_stop", "sl_hit", "atr_stop", "ma_stop"):
                action = "stop_loss"                         # struct / price-hit / ATR / MA stop
            else:
                action = "close"
            side = "sell"
        else:
            action, side = (act or "signal"), "hold"
        pe = self.cfg.pool_entry(code)
        qratio = None
        if action == "entry":   # capital share, or risk-based (sized off the stop)
            qratio = _per_stock_alloc_ratio(self.cfg, it.get("price"), it.get("sl"), pe)
        elif action == "add":   # add size = base per-stock ratio x pyramid fraction
            qratio = (_per_stock_alloc_ratio(self.cfg, it.get("price"), it.get("sl"), pe)
                      * float(it.get("fraction", 1.0)))
        elif it.get("qty_ratio") is not None:                # ATR partial close ratio
            qratio = float(it.get("qty_ratio"))
        reason = it.get("reason", "")
        if not reason and act == "enter":
            reason = "case%s" % it.get("case", "")
        # only surface a take-profit price when the stock has auto_tp enabled
        tp = it.get("tp") if (pe and pe.get("auto_tp")) else None
        return {"symbol": code, "name": name, "side": side, "action": action,
                "reason": reason, "entry": it.get("price"), "sl": it.get("sl"),
                "prev_sl": it.get("prev_sl"),         # stop before this adjust (for old->new display)
                "tp": tp, "bar_time": int(it.get("time", 0) or 0),
                "executed": False, "qty_ratio": qratio,
                "blocked_reason": ("dma" if it.get("dma_blocked")
                                   else ("m15" if it.get("m15_blocked")
                                   else ("ma" if it.get("ma_blocked") else "")))}

    def _state_sig(self, code, name, action, ch):
        """State-change -> /signals item (D1 bull/bear, market bull/bear/buyable).
        Carries no price action; bar_time = the flip's bar time for dedup."""
        return {"symbol": code, "name": name, "side": "hold", "action": action,
                "reason": "", "entry": ch.get("price"), "sl": None, "tp": None,
                "bar_time": int(ch.get("time", 0) or 0), "executed": False, "qty_ratio": None}

    def _market_signals(self, mkt):
        """Build market-index state-change signals (recorded + pinned banner)."""
        if not mkt:
            return []
        out = []
        for ch in mkt.get("d1_changes", []):
            out.append(self._state_sig(MARKET_INDEX, "\u4e0a\u8bc1\u6307\u6570",
                       "mkt_bull" if ch["state"] == "bull" else "mkt_bear", ch))
        for ch in mkt.get("buy_changes", []):
            out.append(self._state_sig(MARKET_INDEX, "\u4e0a\u8bc1\u6307\u6570",
                       "mkt_buyable" if ch["state"] == "buyable" else "mkt_wait", ch))
        return out

    def _m15_confirm(self, bars):
        """M15 same-direction confirm: a bull BOS/CHoCH on the last bar."""
        eng = SMCEngine(length=50, internal_length=5)
        eng.finish_warmup()
        last = len(bars) - 1
        confirmed = False
        for i, (o, h, l, c) in enumerate(bars):
            evs = eng.update(o, h, l, c, i)
            if i == last:
                for ev in evs:
                    if ev.kind in (EV_BULL_BOS, EV_BULL_CHOCH):
                        confirmed = True
        return confirmed

    # ---- entry scan (per new H1 bar) ------------------------------
    def scan_entries(self, ctx, held_symbols, pos_cost=None):
        """Batch-fetch all universe + diag symbols (get_market_data_ex is
        natively multi-code -> one call per timeframe, no threading needed),
        analyze each, return (universe, entry_signals, exit_signals, timeline_signals).
        pos_cost = {symbol: broker avg_cost} -> drives MANUAL-position takeover.
        First call also dumps 1D/1H/1M CHoCH/BOS diagnostics."""
        pos_cost = pos_cost or {}
        universe = self.get_universe(ctx, held_symbols)[:MAX_SCAN]
        diag = [s for s in DIAG_SYMBOLS if s] or list(held_symbols)
        codes = []
        for c in list(universe) + list(diag):
            if c and c not in codes:
                codes.append(c)
        if not codes:
            return universe, [], [], []
        # ---- history readiness gate (NON-blocking; backtest vs live agnostic) ----
        # JunZhi stores tick/1m/5m/1d; 60m/15m are RESAMPLED from 5m on request.
        # When history is local (full download, or backtest preload) the main
        # period is ready immediately -> proceed with NO download and NO wait.
        # Only if it is short do we trigger a ONE-TIME base download (5m/1d) and
        # skip just this scan; later scans re-check and proceed once it lands.
        # Never sleep-block (avoids the under-load stall). Fetches are always
        # count-limited (~300 bars), so we never scan the full multi-year history.
        warmup_n = max(int(self.cfg.p("swing_length", 50)) * 2, 60)
        need = warmup_n + 10
        ready = _period_ready(ctx, codes, PERIOD_MAIN, need)
        self.data_ready = (ready >= need)   # gate for FOLLOW mode: not warm -> mirror source
        # SELF-DOWNLOAD missing history (this account HAS market-data download permission).
        # Download the periods the strategy actually READS -- 1d + 5m base AND 60m/15m
        # DIRECTLY. Earlier we only pulled 5m and relied on JunZhi resampling 60m from it,
        # which can leave 60m short on a fresh store (-> "warming forever"). We now pull the
        # main 60m and 15m explicitly, and RETRY on every warming scan (throttled by
        # HIST_DL_RETRY_SEC) until 60m depth reaches `need`, so an interrupted/partial first
        # download self-heals. Non-blocking: this scan still proceeds with whatever landed.
        if (not self.hist_done) or (ready < need):
            _now_t = time.time()
            if _now_t - getattr(self, "_last_hist_dl", 0.0) >= HIST_DL_RETRY_SEC:
                self._last_hist_dl = _now_t
                self.hist_done = True
                dl_codes = list(codes)
                if MARKET_INDEX not in dl_codes:
                    dl_codes.append(MARKET_INDEX)          # index too -> market gate has depth
                r1 = _ensure_history(ctx, dl_codes, PERIOD_D1, 2600)     # 1d  (direction)
                r2 = _ensure_history(ctx, dl_codes, "5m", 2600)          # 5m  (base / daily-T)
                r3 = _ensure_history(ctx, dl_codes, PERIOD_MAIN, 2600)   # 60m DIRECT (was resample-only)
                r4 = _ensure_history(ctx, dl_codes, PERIOD_M15, 800)     # 15m (entry timing confirm)
                dl_ok = bool(r1 or r2 or r3 or r4)         # at least one download call worked
                ready = _period_ready(ctx, codes, PERIOD_MAIN, need)     # re-check after download
                progressed = ready > getattr(self, "warm_have_prev", -1)
                self.warm_have_prev = ready
                # stall = download API failing, OR 60m depth not growing between retries.
                self.warm_stalls = 0 if (dl_ok and progressed) else (self.warm_stalls + 1)
                # download "failed" (=> allow FOLLOW fallback) only after repeated no-progress
                # retries or a broken download API. Self-download is ALWAYS attempted first.
                self.dl_failed = (not dl_ok) or (self.warm_stalls >= DL_STALL_MAX)
                self.data_ready = (ready >= need)
                _log("history self-download", {"have": ready, "need": need, "dl_ok": dl_ok,
                     "progressed": progressed, "stalls": self.warm_stalls,
                     "dl_failed": self.dl_failed, "codes": len(dl_codes)})
                _flush_logs()
        if ready < need:
            _log("history warming", {"period": PERIOD_MAIN, "have": ready, "need": need,
                 "dl_failed": self.dl_failed})
            _flush_logs()
            return universe, [], [], []
        # data ready -> one-time structure diagnostic (verify CHoCH/BOS on real data)
        if not self.diag_done:
            self.diag_done = True
            probe = (diag or codes)[0] if (diag or codes) else None
            if probe:
                try:
                    self.diag_periods(ctx, probe)
                    self.diag_check_main(ctx, probe)
                except Exception as e:
                    _log("diag_periods FAIL %s" % probe, repr(e))
            for code in (diag or codes)[:5]:
                try:
                    self.diag_smc(ctx, code)
                except Exception as e:
                    _log("diag_smc FAIL %s" % code, repr(e))
            if DIAG_TRACE_SYMBOL:
                try:
                    self.diag_trace(ctx, DIAG_TRACE_SYMBOL)
                except Exception as e:
                    _log("diag_trace FAIL %s" % DIAG_TRACE_SYMBOL, repr(e))
            _flush_logs()
        # config-driven SWING structure dump (debug): set strategy param
        # debug_dump_symbol to a code (or "ALL") -> logs pivots + CHoCH/BOS once
        # per symbol per session for side-by-side comparison vs TradingView.
        dbg = str(self.cfg.p("debug_dump_symbol", "") or "").strip()
        if dbg:
            want = list(codes) if dbg.upper() == "ALL" else [dbg]
            for dcode in want:
                if dcode in self._dumped:
                    continue
                self._dumped.add(dcode)
                try:
                    self.dump_structure(ctx, dcode)
                except Exception as e:
                    _log("dump_structure FAIL %s" % dcode, repr(e))
            _flush_logs()
        # market index gate (computed once): Shanghai Composite D1 bull/bear +
        # 60m buyable. Real buys require market buyable; status is recorded +
        # pinned in the signal history.
        try:
            mkt = self.market_status(ctx)
        except Exception as e:
            _log("market_status FAIL", repr(e)); mkt = None
        # batch market data: one multi-code call per timeframe
        fields = ["open", "high", "low", "close", "volume"]
        m15_required = bool(self.cfg.p("m15_confirm_required", False))
        d1_all = md_ex(ctx, fields, codes, PERIOD_D1, D1_BARS)
        h1_all = md_ex(ctx, fields, codes, PERIOD_MAIN, MAIN_BARS)
        m15_all = md_ex(ctx, fields, codes, PERIOD_M15, M15_BARS) if m15_required else {}
        entry_signals = []
        exit_signals = []
        timeline_signals = list(self._market_signals(mkt))   # market state rows first
        uni_set = set(universe)
        self._bt_raw = 0; self._bt_block = ""    # backtest diag: raw last-bar enters + block reason
        for code in codes:
            # 224b: front-adjust series stale after an ex-rights (front price diverges from
            # the real live price) -> re-download this symbol + skip it this scan (avoids
            # signalling/ordering at a phantom price above the real tradeable range).
            _h1c = (h1_all.get(code, {}) or {}).get("close") or []
            if _h1c and _maybe_redownload_stale(self, ctx, code, float(_h1c[-1])):
                continue
            try:
                res = self.analyze_symbol(code, code in held_symbols,
                                          d1_all.get(code, {}), h1_all.get(code, {}),
                                          m15_all.get(code, {}), mkt,
                                          float(pos_cost.get(code, 0.0) or 0.0))
            except Exception as e:
                _log("analyze_symbol FAIL %s" % code, repr(e)); res = None
            if not res:
                continue
            # cache system/manual ownership for the positions push (WEB takeover_stop UI)
            self._sysmanaged[code] = bool(res.get("system_managed"))
            name = stock_name(ctx, code)
            if res.get("raw_enter"):
                self._bt_raw += 1
                if res.get("block"):
                    self._bt_block = "%s:%s" % (code.split(".")[0], res["block"])
                # FULL TRACE: a real entry intent that did NOT pass a gate (market /
                # daily-MA / ATR / M15 ...) is logged to the WEB trade record as a 'failed'
                # buy with the block reason, so every live entry decision (pass OR fail)
                # leaves a row to diff against the broker's actual fills.
                if not BACKTEST and not res.get("entry") and res.get("block"):
                    blk = res["block"]
                    bkey = "BLK_" + blk.replace("gate:", "g_").replace(" ", "").replace(":", "_").strip("_")
                    _report_failed_entry(self, code, res.get("raw_px") or 0.0, 0, bkey, blk, "")
            if res["entry"] and code in uni_set:
                sig = res["entry"]; sig["name"] = name
                entry_signals.append(sig)
            # actionable SELL/ADD intents on the final bar -> real orders
            for it in res.get("exits", []):
                act = it.get("act")
                exit_signals.append({
                    "symbol": code, "name": name, "act": act,
                    "side": "buy" if act == "add" else "sell",
                    "reason": it.get("reason", ""), "price": it.get("price"),
                    "sl": it.get("sl"), "partial": bool(it.get("partial")),
                    "qty_ratio": it.get("qty_ratio"),
                    "gates_ok": bool(res.get("gates_ok"))})
            # map this symbol's timeline -> signal items, then give same-bar events
            # incrementing seconds (in timeline order) so a within-bar sequence
            # (e.g. close then re-enter on one 60m bar) is distinguishable on the Web.
            sym_tl = [self._intent_signal(it, code, name) for it in res["timeline"]]
            _order_same_bar_seconds(sym_tl)
            timeline_signals.extend(sym_tl)
            # per-stock D1 bull/bear state changes (state_bull / state_bear rows)
            for ch in res.get("d1_states", []):
                timeline_signals.append(self._state_sig(
                    code, name, "state_bull" if ch["state"] == "bull" else "state_bear", ch))
        return universe, entry_signals, exit_signals, timeline_signals

    # ---- daily-T evaluation (per holding) -------------------------
    def mark_dayt_main_sell(self, exit_signals):
        """Called from handlebar after the entry scan: if the main strategy emits a
        SELL/exit signal for a stock that is currently in daily-T SOLD state, cancel
        its buy-back (the position is being exited anyway)."""
        for es in exit_signals or []:
            if es.get("side") != "sell":
                continue
            st = self.dayt.get(es.get("symbol"))
            if st is not None and st.state == DT_SOLD:
                st.cancel_buyback = True

    def run_daily_t(self, ctx, positions, day):
        # Shadow daily-T: evaluate EVERY holding, not just auto_t ones, so the server
        # can accumulate a per-stock T success-rate the operator uses to decide whether
        # to enable REAL daily-T. Only auto_t stocks place real orders; the rest just
        # record PAPER dt_sell/dt_buy signals (executed=0) for the stats. Strategy =
        # 5m RSI/MA (see _dayt_strategy_day); evaluated on TODAY's 5m bars only.
        fields = ["open", "high", "low", "close"]
        for pos in positions:
            code = pos["symbol"]
            can_use = pos.get("can_use_volume", 0)
            if can_use <= 0:
                continue
            entry = self.cfg.pool_entry(code)
            is_real = bool(entry and entry.get("auto_t"))
            st = self.dayt.setdefault(code, DayTState())
            st.reset_for_day(day)
            if st.state == DT_DONE:
                continue
            rec = md_ex(ctx, fields, [code], DAYT_PERIOD, 160).get(code, {})
            bars, times = ohlc_bars_t(rec)
            tidx = [i for i in range(len(bars))                      # today's 5m bar indices
                    if i < len(times) and times[i] > 10 ** 11
                    and time.strftime("%Y%m%d", time.localtime(times[i] / 1000.0)) == day]
            today = [bars[i] for i in tidx]
            today_t = [times[i] for i in tidx]
            # momentum needs only a few 1m bars; RSI needs its warmup window.
            min5 = 2 if DAYT_RULE == "momentum" else (DAYT_RSI_PERIOD + 2)
            if len(today) < min5:
                continue
            # 1m execution layer for the buy-back leg (today only, ~240 bars/day)
            rec1 = md_ex(ctx, fields, [code], DAYT_PERIOD_EXEC, 300).get(code, {})
            b1, t1 = ohlc_bars_t(rec1)
            d1 = [i for i in range(len(b1))
                  if i < len(t1) and t1[i] > 10 ** 11
                  and time.strftime("%Y%m%d", time.localtime(t1[i] / 1000.0)) == day]
            today1 = [b1[i] for i in d1]; today1_t = [t1[i] for i in d1]
            t_ratio = float((entry or {}).get("t_ratio", 50)) / 100.0
            self._advance_dayt(ctx, code, today, today_t, st, can_use,
                               t_ratio, is_real, today1, today1_t)

    def _advance_dayt(self, ctx, code, bars, times, st, can_use, t_ratio, is_real,
                      bars1=None, times1=None):
        # Live daily-T: 5m RSI SELL signal, buy-back executed on 1m bars (stop vs MA20
        # ordered by true time; same-1m-bar -> stop). Re-derive today's events each call
        # and act only on those not yet emitted; a main-strategy SELL (cancel_buyback)
        # skips the buy-back. One round per day -> DT_DONE after the buy (or cancel).
        force_eod = time.strftime("%H%M") >= DAYT_EOD_HHMM
        # SAFETY: the momentum rule is under evaluation (user reviews the sim result
        # first). RULE 2 is buy-first; this live driver emits sell-first, so real orders
        # would be wrong for dip-buys. Keep momentum PAPER-only live until adoption; the
        # normalised sell-first events still record correct paper stats. RSI keeps real.
        if DAYT_RULE == "momentum":
            is_real = False
        prev_close = float((self.prev_close or {}).get(code, 0.0) or 0.0) or None
        kind, events = _dayt_strategy_day(bars, times, force_eod, bars1, times1, code, prev_close,
            self.cfg.p("dayt_up_trig", DAYT_UP_TRIG), self.cfg.p("dayt_dip_trig", DAYT_DN_TRIG))
        kind = kind or "high"
        last_price = bars[-1][3]

        def _do(side, px):
            qty = int(math.floor(can_use * t_ratio / 100.0)) * 100 if side == "sell" else st.sold_qty
            if qty <= 0:
                return
            ok = False
            # decoupled from running/authorized; a REAL order fires only for auto_t
            # stocks under LIVE_TRADING (or BACKTEST). Paper stocks only record. Real
            # orders fill at the live price; the record keeps the trigger price.
            if is_real and (LIVE_TRADING or BACKTEST):
                res = place_order(ctx, _acct(), side, code, last_price, qty, self.cfg)
                ok = bool(res) and all(r["ok"] for r in res)
            if side == "sell":
                st.sold_qty = qty; st.state = DT_SOLD
            else:
                st.state = DT_DONE                 # one round per day
            _log("DAILY-T %s %s" % (side.upper(), code),
                 {"qty": qty, "real": is_real, "live": LIVE_TRADING, "ok": ok, "kind": kind})
            self._report_dayt(code, side, qty, px, is_real and ok, kind)

        # emit the SELL leg (event 0) once
        if st.dt_emitted == 0 and len(events) >= 1 and events[0][0] == "sell":
            _do("sell", events[0][2]); st.dt_emitted = 1
        # BUY leg (event 1) -- unless a main-strategy SELL cancelled the buy-back
        if st.dt_emitted == 1:
            if st.cancel_buyback:
                st.state = DT_DONE                 # exited via main strategy -> no buy-back
            elif len(events) >= 2 and events[1][0] == "buy":
                _do("buy", events[1][2]); st.dt_emitted = 2

    def _report_dayt(self, code, side, qty, price, executed=False, kind="high"):
        # executed=True only when a REAL order was placed and accepted (auto_t +
        # LIVE_TRADING). Paper/shadow rounds report executed=False; the server's
        # daily-T success-rate stats pair dt_sell/dt_buy regardless of executed.
        # kind='dip' -> action gets a '_dip' suffix so high-T and dip-T are separable.
        ts = int(time.time() * 1000)
        try:
            nm = stock_name(None, code)
        except Exception:
            nm = ""
        act = "dt_sell" if side == "sell" else "dt_buy"
        if kind == "dip":
            act += "_dip"
        self.comm.buffered_post("/logs", {"logs": [{
            "level": "info", "tag": "daily_t",
            "message": "%s %s x%d @%.3f %s %s" % (
                side, code, qty, price, kind, "REAL" if executed else "paper"),
            "ts": ts}]})
        # emit a signal -> shows as the auto daily-T (1m) category in signal history
        # and feeds the daily-T success-rate report (action dt_sell/dt_buy[_dip]).
        self.comm.buffered_post("/signals", {"bar_time": ts, "signals": [{
            "symbol": code, "name": nm,
            "side": side, "action": act,
            "reason": "daily_t", "entry": price, "qty": int(qty),
            "bar_time": ts, "executed": bool(executed)}]})
        # real executed orders also land in the trade record (origin=daily_t);
        # paper rounds are NOT written to orders (they are not real trades).
        if not BACKTEST and executed:
            self.comm.buffered_post("/orders", {"orders": [{
                "order_ref": "DT-%s-%s-%d" % (code, side, ts),
                "symbol": code, "name": nm, "side": side,
                "price": price, "volume": int(qty),
                "status": "submitted",
                "order_time": ts, "origin": "daily_t",
                "note": "dayt:%s:%s" % (kind, side)}]})

    # ---- daily-T HISTORY backtest (on-demand, ~1 year, paper only) -----
    @staticmethod
    def _dayt_sig(code, nm, side, price, bar_ms, kind="high"):
        # notional qty=100 (1 lot) so cumulative spread is comparable across the
        # year without a historical position size; success is price-based. kind='dip'
        # appends a '_dip' suffix to the action so high-T and dip-T are separable.
        act = "dt_sell" if side == "sell" else "dt_buy"
        if kind == "dip":
            act += "_dip"
        return {"symbol": code, "name": nm, "side": side,
                "action": act,
                "reason": "daily_t", "entry": float(price), "qty": 100,
                "bar_time": int(bar_ms), "executed": False}

    def _sim_dayt_rounds(self, code, nm, bars, times, today, bars1=None, times1=None):
        """Replay 5m bars day-by-day with the RSI/MA daily-T rule (see
        _dayt_strategy_day), returning paper dt_sell/dt_buy signal dicts stamped at the
        historical bar time. The buy-back leg executes on that day's 1m bars when given
        (bars1/times1, bucketed by day below). One round per day; every day is force-
        settled at the close so each sell has a paired buy. Skips `today` (the live path
        owns it). NB: the history backtest does not model the main-strategy-SELL
        cancellation; that applies live only."""
        out = []
        day1 = {}                         # yyyymmdd -> (1m bars, 1m times) for execution
        if bars1 and times1:
            for i, ms in enumerate(times1):
                if ms > 10 ** 11:
                    d = time.strftime("%Y%m%d", time.localtime(ms / 1000.0))
                    b, t = day1.setdefault(d, ([], []))
                    b.append(bars1[i]); t.append(ms)
        segs = []                         # (yyyymmdd, start, end) consecutive same-day spans
        cur = None; start = 0
        for i, ms in enumerate(times):
            d = time.strftime("%Y%m%d", time.localtime(ms / 1000.0)) if ms > 10 ** 11 else ""
            if d != cur:
                if cur is not None:
                    segs.append((cur, start, i))
                cur = d; start = i
        if cur is not None:
            segs.append((cur, start, len(bars)))
        prev_close = None                 # prior trading day's last close (limit-up/down base)
        for (d, a, b) in segs:
            if not d or d == today:       # skip undated + current day (live owns it)
                if b > a:
                    prev_close = bars[b - 1][3]   # carry close even for skipped days
                continue
            seg = bars[a:b]; segt = times[a:b]
            b1, t1 = day1.get(d, ([], []))
            kind, events = _dayt_strategy_day(seg, segt, True, b1, t1, code, prev_close,
                self.cfg.p("dayt_up_trig", DAYT_UP_TRIG), self.cfg.p("dayt_dip_trig", DAYT_DN_TRIG))  # force_eod
            for (action, ts, px) in events:
                out.append(self._dayt_sig(code, nm, "sell" if action == "sell" else "buy",
                                          px, ts, kind or "high"))
            if b > a:
                prev_close = bars[b - 1][3]        # this day's close -> next day's base
        return out

    def simulate_dayt_history(self, ctx):
        """On-demand (server cmd / WEB button): replay ~1 year of 5m bars per
        pool/held stock through the RSI/MA daily-T rule, recording each day's one
        round as paper dt_sell/dt_buy signals at the historical bar time. Lets the
        operator judge each stock's T success rate before enabling real daily-T.
        Idempotent: identical (symbol, bar_time, action) keys -> server de-dups."""
        codes = list(self.cfg.pool_symbols())
        try:
            for p in query_positions(_acct()):
                s = p.get("symbol")
                if s and s not in codes and p.get("volume", 0) > 0:
                    codes.append(s)
        except Exception:
            pass
        if not codes:
            _log("dayt sim", "no pool/holdings -> skip"); return 0
        today = time.strftime("%Y%m%d")
        fields = ["open", "high", "low", "close"]
        total = 0
        _log("dayt sim START", {"period": DAYT_PERIOD, "codes": len(codes)})
        for code in codes:
            try:
                rec = md_ex(ctx, fields, [code], DAYT_PERIOD, DAYT_SIM_BARS).get(code, {})
                bars, times = ohlc_bars_t(rec)
            except Exception as e:
                _log("dayt sim md_ex FAIL %s" % code, repr(e)); continue
            if len(bars) < DAYT_RSI_PERIOD + 2:
                _log("dayt sim skip %s" % code, {"bars": len(bars)}); continue
            try:                                  # 1m execution layer (~1y); QMT may cap count
                rec1 = md_ex(ctx, fields, [code], DAYT_PERIOD_EXEC, DAYT_SIM_BARS_1M).get(code, {})
                bars1, times1 = ohlc_bars_t(rec1)
            except Exception as e:
                _log("dayt sim md_ex 1m FAIL %s" % code, repr(e)); bars1, times1 = [], []
            nm = stock_name(ctx, code)
            sigs = self._sim_dayt_rounds(code, nm, bars, times, today, bars1, times1)
            if sigs:
                self.comm.post("/signals", {"bar_time": sigs[0]["bar_time"], "signals": sigs})
                total += len(sigs)
            _log("dayt sim %s" % code,
                 {"bars": len(bars), "bars1": len(bars1), "signals": len(sigs)})
            _flush_logs()
        _log("dayt sim DONE", {"period": DAYT_PERIOD, "codes": len(codes), "signals": total})
        return total

    def _run_backtest_symbol(self, ctx, pl):
        """On-demand single-stock backtest (WEB, by start/end date). Reuses analyze_symbol
        (pure) over a windowed history read (md_ex end=), maps the intent timeline via
        _intent_signal, slices to [start,end], derives virtual round P&L, and posts the
        result to /backtest/result tagged by run_id (server-created, idempotent)."""
        run_id = str(pl.get("run_id") or "")
        code = _with_exchange((pl.get("symbol") or "").upper())
        try:
            start = int(pl.get("start_date") or 0)
            end = int(pl.get("end_date") or 0)
        except Exception:
            start = 0; end = 0
        today = int(time.strftime("%Y%m%d"))
        if end <= 0 or end > today:
            end = today
        if not run_id or not code or start <= 0 or start > end:
            self.comm.post("/backtest/result", {"run_id": run_id, "status": "failed",
                                                "error": "bad params"})
            return
        end_ts = str(end) + "150000"
        fields = ["open", "high", "low", "close", "volume"]
        try:
            try:
                _ensure_history(ctx, [code], PERIOD_MAIN, DATA_MAX_BACKDAYS)
                _ensure_history(ctx, [code], PERIOD_D1, 2600)
            except Exception as e:
                _log("bt ensure_history FAIL %s" % code, repr(e))
            d1 = md_ex(ctx, fields, [code], PERIOD_D1, D1_BARS, end=end_ts).get(code, {})
            h1 = md_ex(ctx, fields, [code], PERIOD_MAIN, MAIN_BARS, end=end_ts).get(code, {})
            m15 = md_ex(ctx, fields, [code], PERIOD_M15, M15_BARS, end=end_ts).get(code, {}) \
                if bool(self.cfg.p("m15_confirm_required", False)) else {}
            res = self.analyze_symbol(code, False, d1, h1, m15, None, 0.0)
        except Exception as e:
            _log("bt analyze FAIL %s" % code, repr(e))
            self.comm.post("/backtest/result", {"run_id": run_id, "status": "failed",
                                                "error": repr(e)[:200]})
            return
        if not res:
            self.comm.post("/backtest/result", {"run_id": run_id, "status": "failed",
                                                "error": "insufficient data"})
            return
        name = stock_name(ctx, code)
        tl = [self._intent_signal(it, code, name) for it in res.get("timeline", [])]
        # slice to the requested window [start, end]
        win = [s for s in tl if start <= _date_of(int(s.get("bar_time", 0) or 0)) <= end]
        rows, summary = _backtest_rounds(win)
        out = []
        for i, r in enumerate(rows):
            r["seq"] = i
            out.append(r)
        self.comm.post("/backtest/result", {"run_id": run_id, "status": "done",
                                            "symbol": code, "summary": summary, "signals": out})
        _log("bt done %s" % code, {"run_id": run_id, "signals": len(out),
                                   "rounds": summary.get("round_trips")})

    # ---- commands from heartbeat ----------------------------------
    def apply_commands(self, ctx, commands):
        acks = []
        for cmd in commands or []:
            cid = cmd.get("cmd_id"); typ = cmd.get("type"); pl = cmd.get("payload") or {}
            ok = True; msg = ""
            try:
                if typ == "manual_order":
                    msg = self._manual_order(ctx, pl)   # admin manual buy/sell/close
                elif typ == "kill_switch":
                    self.cfg.running = False
                    _COMPLIANCE.kill_switched = True
                    cnt = 0
                    if bool(pl.get("cancel_all", True)) and not BACKTEST:
                        cnt = _cancel_all_open_orders(self, ctx, _acct())
                    msg = "kill_switch_active canceled=%d reason=%s" % (cnt, pl.get("reason", ""))
                elif typ == "risk_resume":
                    _COMPLIANCE.kill_switched = False
                    if bool(pl.get("start_running", False)):
                        self.cfg.running = True
                    msg = "risk_resumed running=%s" % self.cfg.running
                elif typ == "cancel_all":
                    cnt = 0 if BACKTEST else _cancel_all_open_orders(self, ctx, _acct())
                    msg = "canceled=%d" % cnt
                elif typ == "set_running":
                    if bool(pl.get("running")) and _COMPLIANCE.kill_switched:
                        ok = False; msg = "blocked_by_kill_switch"
                    else:
                        self.cfg.running = bool(pl.get("running"))
                elif typ == "set_capital_limit":
                    self.cfg.capital_limit = float(pl.get("capital_limit", 0) or 0)
                elif typ == "set_params":
                    sp = pl.get("strategy_params", {})
                    if isinstance(sp, dict):
                        self.cfg.params.update(sp)
                elif typ == "plan_add":
                    # WEB price-trigger (price-trigger) plan: buy/sell when price crosses target.
                    code = _with_exchange(str(pl.get("symbol", "")).strip())
                    side = "sell" if str(pl.get("side", "buy")).lower() == "sell" else "buy"
                    trig = "ge" if str(pl.get("trigger_dir", "")).lower() == "ge" else "le"
                    target = float(pl.get("target", 0) or 0)
                    raw_q = int(pl.get("qty", 0) or 0)
                    qty = normalize_order_qty(code, side, raw_q, full_close=(side == "sell" and raw_q > 0)) if raw_q > 0 else 0
                    if not code or target <= 0:
                        ok = False; msg = "bad_plan(code/target)"
                    else:
                        _add_plan(self, {"code": code, "name": pl.get("name", ""),
                                         "side": side, "kind": "price", "qty": qty,
                                         "tier_now": 0.0, "target": round(target, 3),
                                         "trigger": trig, "source": "user",
                                         "note": "web_price_%s" % side})
                elif typ == "plan_cancel":
                    if not _cancel_plan(self, str(pl.get("plan_id", "")), "web_cancel"):
                        msg = "not_found"
                elif typ == "plan_confirm":
                    if not _confirm_plan(self, ctx, str(pl.get("plan_id", ""))):
                        msg = "not_confirmed"
                elif typ == "validate_pool_candidates":
                    # server pushes DeepSeek candidate codes -> run daily tech
                    # filter -> report results back (server decides admission).
                    cand = pl.get("codes") or []
                    results = self.validate_candidates(ctx, cand)
                    self.comm.post("/pool/validation",
                                   {"batch_id": pl.get("batch_id", ""),
                                    "results": results})
                elif typ == "simulate_dayt":
                    # WEB "simulate last year" button -> run the 5m RSI/MA daily-T
                    # history backtest over pool/held stocks and push paper records
                    # (live run_daily_t keeps running in parallel for today).
                    n = self.simulate_dayt_history(ctx)
                    _log("simulate_dayt done", {"signals": n})
                elif typ == "backtest_symbol":
                    # WEB single-stock backtest by start/end date -> /backtest/result.
                    self._run_backtest_symbol(ctx, pl)
                elif typ == "backtest_shard":
                    # Sharded multi-stock backtest (JobScheduler): loop this shard's items,
                    # each item = {run_id,symbol,start_date,end_date}; run + post each,
                    # then ack the shard so the server tracks completion / reassignment.
                    items = pl.get("items") or []
                    for it in items:
                        try:
                            self._run_backtest_symbol(ctx, it)
                        except Exception as e:
                            _log("bt shard item FAIL", repr(e))
                    self.comm.post("/job/shard_done", {"job_id": pl.get("job_id", ""),
                                                       "shard_id": pl.get("shard_id", ""),
                                                       "count": len(items)})
                    _log("backtest_shard done", {"job_id": pl.get("job_id", ""),
                                                 "shard_id": pl.get("shard_id", ""), "n": len(items)})
                elif typ == "fetch_bars":
                    msg = self._handle_fetch_bars(ctx, pl)
                # config_version bumps -> we refresh full config below anyway
                _log("CMD %s" % typ, pl)
            except Exception as e:
                ok = False; msg = repr(e)
                _log("CMD FAIL %s" % typ, repr(e))
            acks.append({"cmd_id": cid, "ok": ok, "msg": msg})
        if acks:
            self.comm.post("/ack", {"results": acks})

    def _handle_fetch_bars(self, ctx, pl):
        """Serve on-demand OHLCV + ICT OB/FVG snapshot for the web chart drawer."""
        req_id = str(pl.get("req_id", "") or "").strip()
        code = _with_exchange(str(pl.get("symbol", "") or "").strip())
        period = str(pl.get("period", "60m") or "60m").strip().lower()
        if period not in ("1d", "60m", "15m", "1m"):
            period = "60m"
        try:
            count = int(pl.get("count", 240) or 240)
        except Exception:
            count = 240
        count = max(30, min(500, count))
        if not req_id or not code:
            return "bad_fetch_bars"
        try:
            rec = md_ex(ctx, ["open", "high", "low", "close", "volume"], [code], period, count).get(code, {})
            nm = stock_name(ctx, code) or ""
            payload = build_bars_payload(code, period, rec or {}, name=nm, req_id=req_id)
            self.comm.post("/bars", payload)
            return "bars=%d" % len(payload.get("bars", []))
        except Exception as e:
            try:
                self.comm.post("/bars", {"req_id": req_id, "symbol": code, "period": period, "bars": [], "error": repr(e)})
            except Exception:
                pass
            return "err:%s" % repr(e)

    def _manual_order(self, ctx, pl):
        """Admin manual buy/sell/close from the position panel. Same three locks as
        auto trading (LIVE_TRADING + running + authorized). Sizing:
          buy : full = pool per-stock size (_buy_qty); half/third/pct = fraction of
                full; amount = yuan / price. capped by available cash.
          sell: full = all sellable; half/third/pct = fraction of can_use_volume;
                amount = yuan / price. capped by holding.
        Executes via the price-chase (limit, +/-0.1, capped +/-2%); note 'manual'
        -> WEB shows the operation reason as manual. After a manual BUY fills, the
        normal MANUAL-position takeover manages its stop/exit (no extra code)."""
        if BACKTEST:
            return "skip:backtest"
        if not (LIVE_TRADING and self.cfg.running and self.cfg.authorized):
            return "blocked:gate(live/running/authorized)"
        side = (pl.get("side") or "").lower()
        code = _with_exchange((pl.get("symbol") or "").upper())   # tolerate bare 6-digit code from WEB
        mode = (pl.get("size_mode") or "full").lower()
        try:
            val = float(pl.get("size_value") or 0)
        except Exception:
            val = 0.0
        if side not in ("buy", "sell") or not code:
            return "bad params"
        cur = _cur_price(ctx, code, 0.0)
        if cur <= 0:
            return "no price %s" % code

        def lot(n):
            return (int(n) // 100) * 100

        if side == "buy":
            acc = query_account(_acct())
            # MANUAL buy = DIRECT execution, NO strategy risk-sizing (per-stock ratio /
            # program budget / gates are skipped). Size straight off spendable buying
            # power (cash + financing, manual-reserve ignored). Three locks still apply
            # (checked at the top of this method). 'shares' = exact share count.
            bp = _buy_power(self, acc, code, ctx, reserve=False)
            if mode == "shares":
                qty = lot(val)                     # exact shares requested
            elif mode == "amount":
                qty = lot(min(val, bp) / cur)      # yuan (capped by buying power)
            elif mode == "half":
                qty = lot((bp * 0.5) / cur)
            elif mode == "third":
                qty = lot((bp / 3.0) / cur)
            elif mode == "pct":
                qty = lot((bp * val / 100.0) / cur)
            else:                                  # full = all spendable buying power
                qty = lot(bp / cur)
            if qty <= 0:
                return "buy qty=0 (no buying power / bad size)"
            ref = _start_chase(self, ctx, "buy", code, qty, cur, "entry:manual")
            return "manual buy %s qty=%d %s" % (code, qty, "ok" if ref else "rej")

        # sell / close
        can = 0
        for p in query_positions(_acct()):
            if p.get("symbol") == code:
                can = int(p.get("can_use_volume", 0) or 0); break
        if can <= 0:
            return "sell: no sellable %s" % code
        if mode == "half":
            qty = lot(can / 2.0)
        elif mode == "third":
            qty = lot(can / 3.0)
        elif mode == "pct":
            qty = lot(can * val / 100.0)
        elif mode == "amount":
            qty = min(can, lot(val / cur))
        else:                                                  # full close -> all sellable
            qty = can
        if qty <= 0:
            return "sell qty=0"
        qty = min(qty, can)
        ref = _start_chase(self, ctx, "sell", code, qty, cur, "exit:manual")
        return "manual sell %s qty=%d %s" % (code, qty, "ok" if ref else "rej")

    # ---- heartbeat + report --------------------------------------
    def heartbeat(self, ctx, snap):
        data = self.comm.post("/heartbeat", {
            "running": self.cfg.running,
            "authorized_local": self.cfg.authorized,
            "offline": False,
            "scanned": snap.get("scanned", 0),
            "hits": snap.get("hits", 0),
            "positions": snap.get("positions", 0),
            "total_asset": snap.get("total_asset", 0.0),
            "available": snap.get("available", 0.0),
            "pnl_day": 0.0, "pnl_total": 0.0,
            "last_bar_time": snap.get("bar_time", 0),
            "rtt_ms": self.comm.last_rtt_ms,
            "compliance": _COMPLIANCE.snapshot(),
            "protections": _PROTECTIONS.snapshot()})
        if data is None:
            return
        # server may have bumped config -> refresh
        sv = int(data.get("config_version", -1))
        if sv != self.cfg.config_version:
            dto = self.comm.get("/config")
            if dto:
                self.cfg.load_from_dto(dto)
                self.cfg.authorized = bool(dto.get("authorized", self.cfg.authorized))
                _log("CONFIG refreshed", {"version": self.cfg.config_version,
                                          "running": self.cfg.running,
                                          "pool": len(self.cfg.stock_pool)})
        self.cfg.authorized = bool(data.get("authorized", self.cfg.authorized))
        self.apply_commands(ctx, data.get("commands"))


def _try_import(mod):
    try:
        __import__(mod)
        return True
    except Exception:
        return False


# =====================================================================
# 10. JUNZHI ENTRY POINTS
# =====================================================================
def _days_since(od, day):
    """Calendar days between YYYYMMDD open-date `od` and today `day`; 999 if unparseable."""
    try:
        import datetime as _dt
        a = _dt.date(int(od[:4]), int(od[4:6]), int(od[6:8]))
        b = _dt.date(int(day[:4]), int(day[4:6]), int(day[6:8]))
        return (b - a).days
    except Exception:
        return 999


def _is_shooting_star(rec, ratio):
    """The FORMING (last) daily bar in `rec` is a shooting star: long upper shadow >=
    `ratio` x the real-body height. Returns (is_star, O, H, C, body, upper)."""
    o = rec.get("open", []); h = rec.get("high", []); c = rec.get("close", [])
    if not o or not h or not c:
        return (False, 0, 0, 0, 0, 0)
    O = float(o[-1]); H = float(h[-1]); C = float(c[-1])
    body = abs(C - O)
    upper = H - max(O, C)
    return (body > 0 and upper >= ratio * body, O, H, C, body, upper)


def _shooting_star_tick(drv, ctx):
    """~14:50 daily-bar shooting-star (long upper shadow) protection for FRESHLY-built
    positions -- catches a chase-high entry error, NOT a long-held winner. Two rules:
      * ENTRY DAY (open_date == today): if today's daily bar closes a shooting star, queue
        the WHOLE position for the NEXT day's 09:15 pre-market sell (you bought a top).
      * NEXT DAYS while FRESH (open within SHOOTING_STAR_FRESH_DAYS) and PROFITABLE: if the
        daily bar is a shooting star, sell HALF now to lock the gain near the reversal.
    Once/day per stock (drv._star_sold). Gated by shooting_star_enabled + the three locks."""
    if BACKTEST or drv is None:
        return
    if not bool(drv.cfg.p("shooting_star_enabled", SHOOTING_STAR_ENABLED)):
        return
    if not (LIVE_TRADING and drv.cfg.running and drv.cfg.authorized):
        return
    hm = _now_hhmm()
    trig = _hhmm(drv.cfg.p("shooting_star_time", SHOOTING_STAR_TIME), _hhmm(SHOOTING_STAR_TIME))
    if hm < trig or hm >= _hhmm("15:00", 1500):        # only in the 14:50-15:00 pre-close window
        return
    day = time.strftime("%Y%m%d")
    if getattr(drv, "_star_sold_day", None) != day:
        drv._star_sold = set()
        drv._star_sold_day = day
    ratio = float(drv.cfg.p("shooting_star_ratio", SHOOTING_STAR_RATIO))
    fresh_days = int(drv.cfg.p("shooting_star_fresh_days", SHOOTING_STAR_FRESH_DAYS))
    try:
        positions = query_positions(_acct())
    except Exception as e:
        _log("shooting_star query ERROR", repr(e)); return
    chase_on = bool(drv.cfg.p("order_chase", True))
    for p in (positions or []):
        code = p.get("symbol")
        vol = int(p.get("volume", 0) or 0)
        if not code or vol <= 0 or code in drv._star_sold:
            continue
        od = str(p.get("open_date", "") or "")
        rec = md_ex(ctx, ["open", "high", "low", "close"], [code], PERIOD_D1, 2).get(code, {})
        is_star, O, H, C, body, upper = _is_shooting_star(rec, ratio)
        if not is_star:
            continue
        # 220 ownership gate: a strategy-owned round always gets the full 219 rules; a
        # MANUAL holding only if takeover_stop (takeover_stop) is checked in its pool entry.
        if not _is_owned(drv, code):
            _pe = drv.cfg.pool_entry(code) or {}
            if not bool(_pe.get("takeover_stop")):
                drv._star_sold.add(code)                # manual w/o takeover -> leave it
                continue
        drv._star_sold.add(code)                        # processed today (star or not-actioned)
        xr = round(upper / body, 2) if body > 0 else 0
        if od == day:
            # ENTRY-DAY shooting star -> queue the WHOLE position for next-day 09:15 sell.
            try:
                _enqueue_deferred_exit(drv, [{"symbol": code, "side": "sell",
                                              "reason": "star_entryday",
                                              "name": p.get("name", "")}], positions, day)
                _add_plan(drv, {"code": code, "name": p.get("name", ""), "side": "sell",
                                "kind": "star_sell", "qty": vol, "tier_now": 0.0,
                                "fvg_source": "", "note": "star_entryday|next_0915"})
                _log("SHOOTING-STAR entry-day -> next 09:15 sell %s" % code,
                     {"O": O, "H": H, "C": C, "x": xr})
            except Exception as e:
                _log("shooting_star defer FAIL %s" % code, repr(e))
            continue
        # NEXT DAYS: fresh-built + profitable -> HALF sell now.
        if _days_since(od, day) > fresh_days:           # not fresh -> long-held winner, skip
            continue
        can = int(p.get("can_use_volume", 0) or 0)
        cost = float(p.get("avg_cost", 0.0) or 0.0)
        last = float(p.get("last_price", 0.0) or 0.0)
        if can <= 0 or cost <= 0 or last <= cost:       # must be sellable AND profitable
            continue
        qty = (can // 2 // 100) * 100                   # sell HALF, rounded to 100
        if qty <= 0:
            continue
        try:
            if chase_on:
                _start_chase(drv, ctx, "sell", code, qty, last, "shooting_star_half")
            else:
                res = place_order(ctx, _acct(), "sell", code, last, qty, drv.cfg)
                _report_order(drv, res, code, "sell", last, "shooting_star_half")
            _add_plan(drv, {"code": code, "name": p.get("name", ""), "side": "sell",
                            "kind": "star_sell", "qty": qty, "tier_now": 0.0,
                            "status": "filled", "fvg_source": "",
                            "note": "star_half|days=%d" % _days_since(od, day)})
            _log("SHOOTING-STAR HALF-SELL %s" % code,
                 {"qty": qty, "can": can, "days": _days_since(od, day),
                  "O": O, "H": H, "C": C, "x": xr})
        except Exception as e:
            _log("shooting_star sell FAIL %s" % code, repr(e))
    _flush_logs()


def _ipo_subscribe_cycle(ctx, drv):
    """Auto IPO subscription: once per trading day (after IPO_SUBSCRIBE_HHMM), top-up subscribe today's
    new STOCKS + convertible BONDS at the issue price for the max allowed quantity. Free to
    subscribe (pay only if allotted) -> effectively risk-free. Gated by cfg auto_ipo + the
    three trade locks (LIVE_TRADING + running + authorized). Idempotent per day (ipo_done_day).
    Uses QMT formula API get_ipo_data(); the official IPO order is a fixed-price BUY at the
    issue price: passorder(23, 1101, acct, code, 11, issuePrice, maxPurchaseNum, ...)."""
    if BACKTEST or drv is None:
        return
    if not (LIVE_TRADING and drv.cfg.running and drv.cfg.authorized):
        return
    if _instance_stale():
        return              # 226: zombie instance must never subscribe IPOs
    if not bool(drv.cfg.p("auto_ipo", AUTO_IPO_ENABLED)):
        return
    day = time.strftime("%Y%m%d")
    if getattr(drv, "ipo_done_day", None) == day:
        return                                       # already ran today
    hhmm = time.strftime("%H%M")
    if hhmm < str(drv.cfg.p("auto_ipo_time", IPO_SUBSCRIBE_HHMM)) or hhmm > "1430":
        return                                       # only in the safe subscription window
    gd = _g("get_ipo_data")
    if gd is None:
        drv.ipo_done_day = day
        _log("ipo: get_ipo_data unavailable", {}); return
    try:
        ipo = gd()                                   # all new issues today (stocks + bonds)
    except Exception as e:
        _log("ipo get_ipo_data ERROR", repr(e)); return
    if not ipo:
        drv.ipo_done_day = day
        _log("ipo: none today", {}); return
    accid = _acct()
    # quota (market-cap based) -> logged for visibility; broker caps over-quota subscriptions.
    gl = _g("get_new_purchase_limit")
    if gl is not None:
        try: _log("ipo quota", gl(accid))
        except Exception: pass
    pf = _g("passorder")
    if pf is None:
        _log("ipo: passorder unavailable", {}); return
    n_ok = 0
    for code in list(ipo.keys()):
        try:
            info = ipo[code] or {}
            price = float(info.get("issuePrice") or 0.0)
            qty = int(info.get("maxPurchaseNum") or 0)          # top qty = max allowed for the issue
            if qty <= 0 or price <= 0:
                _log("ipo skip %s" % code, {"px": price, "qty": qty}); continue
            # new-stock/new-bond subscription = fixed-price BUY (op 23) at issue price (prType 11), top qty.
            # strategyName 'XBY' -> our deal-remark so the sync attributes it to the strategy.
            pf(23, 1101, accid, code, 11, price, qty, "XBY", 1, ctx)
            n_ok += 1
            _log("IPO SUBSCRIBE %s" % code,
                 {"name": info.get("name"), "type": info.get("type"), "px": price, "qty": qty})
        except Exception as e:
            _log("ipo subscribe FAIL %s" % code, repr(e))
    drv.ipo_done_day = day
    _log("ipo done", {"subscribed": n_ok, "issues": len(ipo), "day": day})
    _flush_logs()


def _follow_cycle(ctx, drv):
    """FALLBACK only. Priority is ALWAYS self-download (scan_entries pulls 60m/15m and
    retries). This mirrors the server-designated analysis-source's latest signals onto
    THIS account ONLY when self-download has FAILED/STALLED (drv.dl_failed True) AND local
    data still isn't warm (drv.data_ready False). Buys are sized LOCALLY by _buy_qty (own
    balance/risk), only for symbols in THIS pool; sells only for symbols THIS account holds.
    Same three-lock as local execution (LIVE_TRADING + running + authorized + tradeable).
    Global switch on the server: /follow returns enabled=false when off -> no-op. Once the
    self-download recovers (data_ready True) the client auto-returns to its own scan."""
    if BACKTEST or drv is None:
        return
    if getattr(drv, "data_ready", False):
        return                                    # own data warm -> local scan drives it
    if not getattr(drv, "dl_failed", False):
        return                                    # PRIORITY: still self-downloading (or not
                                                  # yet given up) -> wait for own data, do NOT
                                                  # follow yet. Follow only after download fails.
    try:
        resp = drv.comm.get("/follow")
    except Exception as e:
        _log("follow fetch ERROR", repr(e)); return
    if not resp or not resp.get("enabled"):
        return                                    # global follow switch off
    src = resp.get("source"); bar = int(resp.get("bar") or 0)
    if not src or bar <= 0 or bar == getattr(drv, "last_follow_bar", 0):
        return                                    # no source / nothing new this source bar
    # session + live three-lock (identical to the handlebar execution gate)
    _phase = _session_phase(drv.cfg)
    _guard = bool(drv.cfg.p("session_guard_enabled", SESSION_GUARD))
    _tradeable = (not _guard) or _tradeable_now(_phase)
    if not (LIVE_TRADING and drv.cfg.running and drv.cfg.authorized and _tradeable):
        return
    try:
        acc = query_account(_acct()); positions = query_positions(_acct())
    except Exception as e:
        _log("follow query ERROR", repr(e)); return
    held = set(p["symbol"] for p in (positions or []))
    posmap = {p["symbol"]: p for p in (positions or [])}
    entry_signals = []
    for e in (resp.get("entries") or []):
        code = e.get("symbol")
        if not code or code in held:
            continue
        if not drv.cfg.pool_entry(code):          # not in MY pool -> local pool still bounds it
            continue
        entry_signals.append({"symbol": code, "name": e.get("name"),
                              "entry": e.get("price") or 0.0, "sl": e.get("sl"),
                              "reason": "follow"})
    exit_signals = []
    for x in (resp.get("exits") or []):
        code = x.get("symbol")
        if not code or code not in held:          # only sell what I actually hold
            continue
        px = x.get("price") or 0.0
        if px <= 0:                               # no source price -> use my holding's last price
            px = float(posmap.get(code, {}).get("last_price", 0.0) or 0.0)
        if px <= 0:
            continue
        exit_signals.append({"symbol": code, "name": x.get("name"), "side": "sell",
                             "price": px, "reason": x.get("reason") or "follow_exit"})
    drv.last_follow_bar = bar                      # mark mirrored (even if nothing to do)
    if not entry_signals and not exit_signals:
        return
    _log("FOLLOW src=%s bar=%s" % (str(src)[:14], bar),
         {"buys": len(entry_signals), "sells": len(exit_signals)})
    try:
        execute_signals(ctx, drv, entry_signals, exit_signals, acc, positions, held,
                        time.strftime("%Y%m%d"))
    except Exception as e:
        _log("follow execute ERROR", repr(e))


def _live_comm_cycle(ctx, drv):
    """LIVE/SIM comm tick (NOT backtest). Driven by the init() schedule_run timer
    every HEARTBEAT_SEC so it runs on a FIXED interval independent of new K-lines
    (handlebar is K-line-driven -> idle between bars / after hours). Does the light
    comm work only -- register, push positions/account (throttled), heartbeat
    (pulls + applies server commands incl. validate_pool_candidates) -- NOT the
    heavy entry scan (that stays on the per-bar handlebar path)."""
    if BACKTEST or drv is None:
        return
    # register once (same guard as handlebar; whichever path runs first wins)
    if not drv.registered:
        try:
            if drv.comm.register(host_info="junzhi-timer"):
                drv.registered = True
                d = drv.comm.get("/config")
                if d:
                    drv.cfg.load_from_dto(d)
                _log("REGISTER ok (timer)", {"pool": len(drv.cfg.stock_pool)})
        except Exception as e:
            _log("timer register ERROR", repr(e)); return
    try:
        acc = query_account(_acct())
        positions = query_positions(_acct())
    except Exception as e:
        _log("timer query ERROR", repr(e)); acc = {}; positions = []
    bar_time = int(time.time() * 1000)
    day = time.strftime("%Y%m%d")
    now = time.time()
    if now - drv.last_pos_push >= POS_PUSH_SEC:
        drv.last_pos_push = now
        try:
            _report_positions_account(ctx, drv, positions, acc, bar_time, day)
        except Exception as e:
            _log("timer positions ERROR", repr(e))
    # live daily-T shadow on the timer too (not just handlebar) so today's
    # real-time T simulation keeps running even when handlebar is idle (sparse
    # ticks / after a bar closes). Decoupled from the history backtest (which
    # skips today). State machine is idempotent across calls.
    try:
        drv.run_daily_t(ctx, positions, day)
    except Exception as e:
        _log("timer run_daily_t ERROR", repr(e))
    # after-hours fixed-price submission (15:05, STAR/ChiNext) on the timer too.
    try:
        _afterhours_tick(drv, ctx)
    except Exception as e:
        _log("timer afterhours ERROR", repr(e))
    # pre-market auction driver on the timer too -> the 09:15/09:24/09:30 windows
    # fire even when handlebar is idle (pre-open: no ticks / new bars yet).
    try:
        _premarket_tick(drv, ctx)
    except Exception as e:
        _log("timer premarket_tick ERROR", repr(e))
    # advance price-chases on the timer too (idle/after-hours between ticks).
    try:
        _advance_chases(drv, ctx)
    except Exception as e:
        _log("timer advance_chases ERROR", repr(e))
    # 220: advance plan tasks (pullback-wait buys / price-trigger buy-sell) on the timer too.
    try:
        _advance_plans(drv, ctx)
    except Exception as e:
        _log("timer advance_plans ERROR", repr(e))
    # FOLLOW mode: if this client's own history isn't warm (fresh machine / limited data
    # permission), mirror the analysis-source's latest signals (server-gated; no-op when
    # the global follow switch is off or own data is ready).
    try:
        _follow_cycle(ctx, drv)
    except Exception as e:
        _log("timer follow ERROR", repr(e))
    # AUTO IPO: once/day (after 10:30) top-up subscribe today's new stocks + convertible
    # bonds (free; pay only if allotted). No-op unless cfg.auto_ipo is on + trade locks pass.
    try:
        _ipo_subscribe_cycle(ctx, drv)
    except Exception as e:
        _log("timer ipo ERROR", repr(e))
    # shooting-star half-sell: ~14:50 trim profitable holdings printing a daily long-upper-
    # shadow reversal candle. No-op unless enabled + trade locks pass + inside the window.
    try:
        _shooting_star_tick(drv, ctx)
    except Exception as e:
        _log("timer shooting_star ERROR", repr(e))
    # the timer interval IS the heartbeat cadence -> beat every tick (and stamp
    # drv.last_hb so a coincident handlebar bar won't double-beat).
    drv.last_hb = now
    snap = {"scanned": 0, "hits": 0, "positions": len(positions),
            "total_asset": acc.get("total_asset", 0.0),
            "available": acc.get("available", 0.0), "bar_time": bar_time}
    try:
        drv.heartbeat(ctx, snap)
    except Exception as e:
        _log("timer heartbeat ERROR", repr(e))
    drv.comm.flush()
    _flush_logs()


_TIMER_TICKS = [0]


def _xby_on_timer(ContextInfo):
    """QMT schedule_run / run_time callback target (module-level so run_time can
    resolve it by name). Drives the live comm cycle every HEARTBEAT_SEC. Logs a
    breadcrumb every fire so we can confirm the timer actually fires (esp. after
    close, when handlebar is no longer tick-driven)."""
    _TIMER_TICKS[0] += 1
    _log("TIMER tick", {"n": _TIMER_TICKS[0]})
    drv = getattr(ContextInfo, "xby", None)
    try:
        _live_comm_cycle(ContextInfo, drv)
    except Exception as e:
        _log("on_timer ERROR", repr(e))


def _init_ensure_year_data(drv, ctx):
    """First-run initialization gate: make sure ~1 YEAR of history for the stock pool +
    market index is present BEFORE trading starts. If 60m depth is already >= need (warm
    local cache from a prior session), skip fast. Otherwise SYNCHRONOUSLY download 1d/60m/
    15m/5m over ~1yr (capped to the account's DATA_MAX_BACKDAYS permission window) so the
    client boots WARM and self-analyzes from the first bar rather than warming lazily.
    Pool comes from the config self_test just loaded; if empty (register failed / empty
    pool) we still deep-download the index (market gate) and the per-scan retry fills the
    pool later. Best-effort: never fatal -- on any error the scan_entries retry is backup."""
    codes = list(drv.cfg.pool_symbols() or [])
    dl = list(codes)
    if MARKET_INDEX not in dl:
        dl.append(MARKET_INDEX)                       # index -> market gate depth
    probe = codes[:3] if codes else [MARKET_INDEX]
    warmup_n = max(int(drv.cfg.p("swing_length", 50)) * 2, 60)
    need = warmup_n + 10
    have = _period_ready(ctx, probe, PERIOD_MAIN, need)
    if have >= need:                                  # restart with warm cache -> skip heavy DL
        drv.data_ready = True
        drv.hist_done = True
        _log("init history: already warm", {"have": have, "need": need, "codes": len(dl)})
        return
    _log("init history: downloading ~1yr (blocking until ready)",
         {"have": have, "need": need, "codes": len(dl), "days": DATA_MAX_BACKDAYS})
    _flush_logs()
    _ensure_history(ctx, dl, PERIOD_D1, DATA_MAX_BACKDAYS)     # 1d  ~1yr (direction context)
    _ensure_history(ctx, dl, PERIOD_MAIN, DATA_MAX_BACKDAYS)   # 60m ~1yr (main analysis, DIRECT)
    _ensure_history(ctx, dl, PERIOD_M15, DATA_MAX_BACKDAYS)    # 15m ~1yr (entry timing confirm)
    _ensure_history(ctx, dl, "5m", DATA_MAX_BACKDAYS)          # 5m  ~1yr (daily-T / base)
    have = _period_ready(ctx, probe, PERIOD_MAIN, need)
    drv.data_ready = (have >= need)
    drv.hist_done = True                              # init did the deep download
    drv._last_hist_dl = time.time()                   # throttle: scan won't re-DL immediately
    _log("init history: done", {"have": have, "need": need, "ready": drv.data_ready})
    _flush_logs()


def init(ContextInfo):
    _mark("INIT ENTERED")          # diagnostic: confirms JunZhi actually called init()
    ContextInfo._xby_inited = False
    _log_reset()
    # JunZhi injects editable params (verbatim, quotes included) AFTER module
    # load -> normalize here, BEFORE anything reads them. Fixes "invalid access
    # key" / HMAC mismatch when the user typed quotes around string params, and
    # recomputes _ACCT_TYPE from the real injected ACCOUNT_TYPE (0/1).
    global SERVER_IP, SERVER_PORT, SERVER_ACCT, TRADING_PWD, ACCESS_KEY, JUNZHI_ACCID, _ACCT_TYPE, LIVE_TRADING
    SERVER_IP = _param_str(SERVER_IP)
    SERVER_ACCT = _param_str(SERVER_ACCT)
    TRADING_PWD = _param_str(TRADING_PWD)
    ACCESS_KEY = _param_str(ACCESS_KEY)
    LIVE_TRADING = _param_bool(LIVE_TRADING)   # GUI checkBox (allow real orders) -> real bool
    JUNZHI_ACCID = _param_str(JUNZHI_ACCID)
    try:
        SERVER_PORT = int(_param_str(SERVER_PORT))
    except Exception:
        pass
    # LIVE model-trade: JunZhi INJECTS the panel-selected account into the globals
    # `account` / `accountType` (this is how the official MA-cross live example does
    # it does NOT hard-code an id or call set_account). Follow the panel instead of
    # duplicating the account input. In editor/backtest these globals are absent.
    _panel_acct = None
    _panel_type = None
    try:
        _panel_acct = account          # platform-injected in model-trade/live
    except NameError:
        _panel_acct = None
    try:
        _panel_type = accountType      # 'STOCK' (normal) / 'CREDIT' (margin) etc.
    except NameError:
        _panel_type = None
    if _panel_acct:
        JUNZHI_ACCID = _param_str(_panel_acct)
    if _panel_type:
        _ACCT_TYPE = _param_str(_panel_type).upper()
    else:
        _ACCT_TYPE = _acct_type_str(ACCOUNT_TYPE)
    _log("ENV params normalized", {"SERVER_IP": SERVER_IP, "SERVER_PORT": SERVER_PORT,
                                   "SERVER_ACCT": SERVER_ACCT, "ACCESS_KEY_len": len(ACCESS_KEY),
                                   "JUNZHI_ACCID": JUNZHI_ACCID, "acct_type": _ACCT_TYPE,
                                   "panel_injected": bool(_panel_acct),
                                   "LIVE_TRADING": LIVE_TRADING})
    if not BACKTEST:
        _instance_write()   # 226: newest init owns trading -> any zombie instance
                            # left over from a param toggle/reload stops ordering
    drv = Driver()
    ContextInfo.xby = drv
    if not BACKTEST:
        try:
            _load_deferred(drv)   # restore the next-auction queue (overnight restart)
        except Exception as e:
            _log("load_deferred ERROR", repr(e))
        try:
            _load_owned(drv)      # restore strategy-owned rounds (survive restart)
        except Exception as e:
            _log("load_owned ERROR", repr(e))
        try:
            _load_plans(drv)      # 220: restore active plan tasks (survive restart)
        except Exception as e:
            _log("load_plans ERROR", repr(e))
        try:
            _PROTECTIONS.bind_file(_state_path(PROTECTIONS_STATE_FILE))
            _PROTECTIONS.load()
        except Exception as e:
            _log("load_protections ERROR", repr(e))
    # Account binding. BACKTEST: bind the virtual testS account (needed so the
    # backtest trade fns fill). LIVE: the panel already bound the account (account/
    # accountType globals) -> do NOT call set_account (matches MA-cross; calling it
    # can conflict with the panel's trade-strategy account binding). passorder /
    # get_trade_detail_data receive the account explicitly via _acct()/_acct_ty().
    if BACKTEST:
        try:
            ContextInfo.set_account(BACKTEST_ACCID)
            _log("set_account", {"acct": BACKTEST_ACCID, "backtest": True})
        except Exception as e:
            _log("set_account FAIL", repr(e))
    else:
        _log("account from panel", {"acct": JUNZHI_ACCID, "type": _ACCT_TYPE,
                                    "panel_injected": bool(_panel_acct)})
    # BACKTEST: FUND the virtual backtest account by writing ContextInfo.capital in
    # init (it is settable; the engine reads it as the backtest initial capital).
    # Without this it reads -1 (unfunded) and trade functions never fill.
    if BACKTEST:
        try:
            ContextInfo.capital = BACKTEST_PRINCIPAL
            _log("set capital", {"capital": BACKTEST_PRINCIPAL})
        except Exception as e:
            _log("set capital FAIL", repr(e))
    try:
        drv.self_test(ContextInfo)
    except Exception as e:
        _log("self_test ERROR", repr(e))

    # First-run data gate: ensure ~1yr of pool+index history is downloaded BEFORE the
    # trading timers start, so the client boots WARM (self-analyzes immediately) instead
    # of warming lazily / falling back to follow. Skips fast on a warm restart. Best-effort
    # (scan_entries retry is the backup). LIVE/SIM only -- backtest has its own data path.
    if not BACKTEST:
        try:
            _init_ensure_year_data(drv, ContextInfo)
        except Exception as e:
            _log("init history ensure ERROR", repr(e))

    # LIVE/SIM only: handlebar is K-line-driven (fires only when a new main-period
    # bar forms) -> after hours / between bars nothing runs and the model looks
    # "exited". Register a FIXED-interval timer (QMT schedule_run; run_time as
    # fallback) so the comm cycle (register + heartbeat + pull/apply commands incl.
    # the pool validate round) keeps running independent of bars. Live trading uses
    # this SAME path; sim differs only by LIVE_TRADING (no real orders). Backtest
    # replays every bar -> needs no timer.
    if not BACKTEST:
        # Register BOTH timers (not fallback): schedule_run was observed to register
        # but NOT fire after market close in this JunZhi; run_time may behave
        # differently. Whichever fires drives the comm cycle; _xby_on_timer logs a
        # "TIMER tick" each fire so we can see which one works. Harmless if both fire
        # (shared drv.last_hb throttle dedupes heartbeats).
        try:
            import datetime as _dt
            ContextInfo.schedule_run(_xby_on_timer, "20991231235959", -1,
                                     _dt.timedelta(seconds=HEARTBEAT_SEC), "xby_hb")
            _log("schedule_run ok", {"every_s": HEARTBEAT_SEC, "name": "xby_hb"})
        except Exception as e:
            _log("schedule_run FAIL", repr(e))
        try:
            ContextInfo.run_time("_xby_on_timer", "%dnSecond" % HEARTBEAT_SEC,
                                 time.strftime("%Y-%m-%d %H:%M:%S"))
            _log("run_time ok", {"every_s": HEARTBEAT_SEC})
        except Exception as e:
            _log("run_time FAIL", repr(e))


def _refresh_prev_close(ctx, drv, symbols, day):
    """Cache each held symbol's prior trading-day close once per day; used as
    the day-P&L base (today's gain = (last - prev_close) * volume).

    Primary source = QMT get_full_tick()['lastClose'] (per QMT KB the canonical
    A-share prev-close: day change = lastPrice/lastClose - 1). It is populated for
    STOCK/CREDIT accounts where the position field m_dLastSettlementPrice is 0
    (the reason day P&L was stuck at 0), and it is RAW (same basis as the position
    m_dLastPrice) so day P&L stays dividend-basis consistent. md_ex 1d close is
    only a fallback (front-adjusted now, and may be empty in live/sim)."""
    if drv.prev_close_day != day:
        drv.prev_close = {}
        drv.prev_close_day = day
    need = [s for s in symbols if s not in drv.prev_close]
    if not need:
        return
    # primary: full-tick lastClose (authoritative, raw, account-type independent)
    ft = getattr(ctx, "get_full_tick", None) or _g("get_full_tick")
    if ft is not None:
        try:
            tk = ft(need) or {}
            for code in need:
                lc = (tk.get(code) or {}).get("lastClose", 0.0)
                try:
                    lc = float(lc)
                except Exception:
                    lc = 0.0
                if lc > 0:
                    drv.prev_close[code] = lc
        except Exception as e:
            _log("full_tick prevclose FAIL", repr(e))
    # fallback: md_ex 1d for any symbol full-tick did not cover
    miss = [s for s in need if s not in drv.prev_close]
    if miss:
        md = md_ex(ctx, ["close"], miss, "1d", 2)
        for code in miss:
            cl = (md.get(code) or {}).get("close") or []
            if len(cl) >= 2:
                drv.prev_close[code] = cl[-2]    # last bar may be today's forming bar
            elif cl:
                drv.prev_close[code] = cl[-1]


def _report_positions_account(ctx, drv, positions, acc, bar_time, day):
    """Push positions + account with live price / floating P&L / day P&L."""
    held = [p["symbol"] for p in positions if p.get("volume", 0) > 0]
    _refresh_prev_close(ctx, drv, held, day)
    pos_out = []
    day_sum = 0.0
    float_sum = 0.0
    for p in positions:
        vol = p.get("volume", 0)
        last = p.get("last_price", 0.0) or 0.0
        pc = drv.prev_close.get(p["symbol"], 0.0) or 0.0  # full_tick lastClose (authoritative, raw)
        if pc <= 0:                                        # fallback: broker settlement field (0 for stocks)
            pc = p.get("prev_close", 0.0) or 0.0
        # Day-P&L base: positions OPENED TODAY count from OUR cost (avg_cost), NOT
        # yesterday's close -- we didn't hold it yesterday, so the pre-buy move isn't
        # ours (user 2026-06-25: a same-day buy showed the stock's full +10% as "day
        # P&L"; should be just our gain since buying). Held-from-before -> vs prev_close.
        opened_today = bool(p.get("open_date", "")) and p.get("open_date", "") == day
        base = (p.get("avg_cost", 0.0) or 0.0) if opened_today else pc
        # SANITY GUARD: an A-share can't move >50% intraday (limit +/-10/20%). If
        # |last-base| exceeds that, base is a WRONG-basis price (dividend-adjusted
        # md_ex close / settlement-transient) -> day P&L would explode. Treat as 0.
        day_pnl = 0.0
        if last > 0 and base > 0 and vol and abs(last - base) <= last * 0.5:
            day_pnl = (last - base) * vol
        fpnl = p.get("position_profit", 0.0) or 0.0
        day_sum += day_pnl
        float_sum += fpnl
        pos_out.append({"symbol": p["symbol"], "name": stock_name(ctx, p["symbol"]),
                        "volume": vol, "can_use_volume": p.get("can_use_volume", 0),
                        "avg_cost": p.get("avg_cost", 0.0), "price": last,
                        "market_value": p.get("market_value", 0.0),
                        "pnl": fpnl, "pnl_pct": p.get("profit_rate", 0.0),
                        "day_pnl": day_pnl, "open_date": p.get("open_date", ""),
                        # true=strategy(system) buy(auto stop mgmt) / false=manual buy.
                        # owned (active strategy round) is authoritative even before the
                        # H1 scan caches _sysmanaged, so a just-bought stock is correctly
                        # system-managed immediately. Unknown+not owned -> manual(editable).
                        "system_managed": bool(_is_owned(drv, p["symbol"])
                                               or getattr(drv, "_sysmanaged", {}).get(p["symbol"], False)),
                        "round_active": bool(_is_owned(drv, p["symbol"]))})
    if positions:
        drv.comm.buffered_post("/positions", {"bar_time": bar_time, "positions": pos_out})
    if acc:
        drv.comm.buffered_post("/account", {"bar_time": bar_time,
            "total_asset": acc.get("total_asset", 0.0),
            "available": acc.get("available", 0.0),
            # buy_power = spendable buying power for MANUAL orders (cash + financing,
            # no manual-reserve deduction) -> WEB buy panel shows it as the max.
            "buy_power": _buy_power(drv, acc, None, None, reserve=False),
            "market_value": acc.get("market_value", 0.0),
            "pnl_day": day_sum, "pnl_total": float_sum})


def _post_fills(drv, orders):
    """POST a batch of REAL broker fills to /orders (origin=broker), dedup'd against
    refs already sent this session. Server also dedups on (client_id, order_ref), so
    re-sends are harmless; this just trims redundant HTTP. Returns count posted."""
    fresh = [o for o in orders if o.get("order_ref") not in drv._reported_fills]
    if not fresh:
        return 0
    for o in fresh:
        o["name"] = stock_name(None, o["symbol"])
        drv._reported_fills.add(o["order_ref"])
    # chunk so a huge backfill doesn't make one oversized payload
    for i in range(0, len(fresh), 200):
        drv.comm.buffered_post("/orders", {"orders": fresh[i:i + 200]})
    return len(fresh)


def _backfill_fills(drv):
    """One-time: pull broker DEAL history and report it as the authoritative trade
    record. Without this, positions bought before the server started tracking have
    only sell legs -> FIFO finds no buy -> realized P&L shows 0. Idempotent (dedup)."""
    accid = _acct()
    if not accid:
        return
    days = min(int(drv.cfg.p("fill_backfill_days", 360)), DATA_MAX_BACKDAYS)  # cap to permission
    end = time.strftime("%Y%m%d")
    start = time.strftime("%Y%m%d", time.localtime(time.time() - days * 86400))
    orders = query_history_deals(accid, start, end)
    n = _post_fills(drv, orders)
    _log("broker-fill backfill (once)", {"days": days, "start": start, "end": end,
         "deals": len(orders), "posted": n})
    _flush_logs()


def handlebar(ContextInfo):
    drv = getattr(ContextInfo, "xby", None)
    if drv is None:
        return
    try:
        is_last = ContextInfo.is_last_bar()
    except Exception:
        is_last = True
    if not BACKTEST and not is_last:
        return   # live/sim: only the real-time forming bar (backtest: every bar)

    # one-time mode note (diagnostic): is_last_bar=True means THIS is a live/sim
    # forming bar -> backtest orders are blocked by the safety lock; a real JunZhi
    # historical backtest replays bars with is_last_bar=False.
    if BACKTEST and not getattr(drv, "_bt_noted", False):
        drv._bt_noted = True
        _log("BT MODE", {"is_last_bar": is_last,
             "hint": "is_last=True => live/sim (orders OFF); historical backtest should be False"})
        # confirm whether the virtual backtest account (testS) is queryable; if it
        # returns empty/0, buy sizing falls back to BACKTEST_PRINCIPAL (orders still fire).
        try:
            _ba = query_account(_acct()); _bp = query_positions(_acct())
            # ctx.capital = the backtest GUI 'initial capital'. ALL JunZhi backtest
            # examples size off ContextInfo.capital (NOT get_trade_detail_data ACCOUNT,
            # which returns 0 in backtest -- that's normal). If ctx.capital is 0/None
            # the backtest config has no funds set -> order_shares can't fill.
            try:
                _cap = getattr(ContextInfo, "capital", None)
            except Exception:
                _cap = None
            try:
                _dbt = getattr(ContextInfo, "do_back_test", None)
            except Exception:
                _dbt = None
            drv._bt_capital = float(_cap) if _cap else 0.0
            # do_back_test True => real BACKTEST mode (trade fns fill a virtual acct).
            # False => 'simulation run' mode where JunZhi makes trade fns a NO-OP
            # (capital=-1, passorder ret=0, never fills) -> user must use BACKTEST
            # mode, not the run/simulation mode.
            _log("BT ACCT", {"acct": _acct(), "ty": _acct_ty(),
                 "total_asset": _ba.get("total_asset", 0.0),
                 "available": _ba.get("available", 0.0), "npos": len(_bp),
                 "ctx_capital": _cap, "do_back_test": _dbt,
                 "cap_ratio%": drv.cfg.p("per_stock_capital_ratio", 0),
                 "risk_ratio%": drv.cfg.p("per_stock_risk_ratio", 0),
                 "principal_fallback": BACKTEST_PRINCIPAL})
            # active gate set used this backtest (NOTE m15 is ALWAYS skipped in BT).
            _log("BT GATES", {"mkt_d1": drv.cfg.p("gate_mkt_d1", True),
                 "mkt_buyable": drv.cfg.p("gate_mkt_buyable", True),
                 "stock_d1": drv.cfg.p("gate_stock_d1", False),
                 "ma60m": drv.cfg.p("gate_ma", True),
                 "daily_ma": drv.cfg.p("gate_daily_ma", True),
                 "m15_BTskips": drv.cfg.p("m15_confirm_required", False)})
        except Exception as e:
            _log("BT ACCT FAIL", repr(e))

    try:
        bar_time = ContextInfo.get_bar_timetag(ContextInfo.barpos)
    except Exception:
        bar_time = int(time.time() * 1000)
    day = time.strftime("%Y%m%d", time.localtime(bar_time / 1000.0)) \
        if bar_time > 10 ** 11 else time.strftime("%Y%m%d")

    # BACKTEST: window all md_ex fetches to THIS replay bar (else JunZhi returns
    # the latest live data -> the whole backtest sees "now"). end_time='YYYYMMDDHHMMSS'.
    if BACKTEST:
        f = _g("timetag_to_datetime")
        try:
            _BT_END[0] = f(bar_time, "%Y%m%d%H%M%S") if f else None
        except Exception:
            _BT_END[0] = None

    # ensure registered (live/sim only; BACKTEST uses built-in config defaults
    # and does NOT chat with the C# server -> JunZhi's own backtest report shows
    # positions/fills; avoids per-bar HTTP slowdown).
    if not BACKTEST and not drv.registered:
        if drv.comm.register(host_info="junzhi-handlebar"):
            drv.registered = True
            d = drv.comm.get("/config")
            if d:
                drv.cfg.load_from_dto(d)

    # one-time: backfill REAL broker fill history so FIFO has the buy legs for
    # positions opened before tracking began / entered manually (fixes per-stock
    # realized P&L showing 0). Idempotent; needs a registered comm to post.
    if not BACKTEST and drv.registered and not drv.fills_done:
        drv.fills_done = True
        try:
            _backfill_fills(drv)
        except Exception as e:
            _log("backfill_fills ERROR", repr(e))

    # account + positions
    acc = query_account(_acct())
    positions = query_positions(_acct())
    held = set(p["symbol"] for p in positions if p.get("volume", 0) > 0)
    # BACKTEST: testS reports no positions -> drive held off the internal fill
    # book (reflects fills through the previous bar) so scan dedup / diagnostics
    # see actual holdings, not an always-empty broker query.
    if BACKTEST:
        _bk = getattr(drv, "_bt_book", {}) or {}
        held = set(c for c, b in _bk.items() if b.get("vol", 0) > 0)

    # ---- daily-T (decoupled from running/authorized) ----
    try:
        drv.run_daily_t(ContextInfo, positions, day)
    except Exception as e:
        _log("run_daily_t ERROR", repr(e))

    # ---- entry scan: once per new H1 bar ----
    h1_key = bar_time
    if drv.last_h1_bar != h1_key:
        drv.last_h1_bar = h1_key
        try:
            # real avg cost per holding -> manual-position takeover uses it as the
            # profit-only stop basis (only a stop ABOVE cost can sell).
            pos_cost = {p["symbol"]: float(p.get("avg_cost", 0.0) or 0.0)
                        for p in (positions or [])}
            universe, entry_signals, exit_signals, timeline_signals = drv.scan_entries(
                ContextInfo, held, pos_cost)
        except Exception as e:
            _log("scan_entries ERROR", repr(e))
            universe, entry_signals, exit_signals, timeline_signals = [], [], [], []
        # a main-strategy SELL on a stock cancels its pending daily-T buy-back
        try:
            drv.mark_dayt_main_sell(exit_signals)
        except Exception as e:
            _log("mark_dayt_main_sell ERROR", repr(e))
        if not BACKTEST:
            # report scan + signals to server (live/sim monitoring only)
            drv.comm.buffered_post("/scan", {"bar_time": bar_time,
                                             "scanned": len(universe), "items": []})
            if timeline_signals:
                drv.comm.buffered_post("/signals", {"bar_time": bar_time,
                    "signals": timeline_signals})
            # entry_signals are reported AFTER execution (below) so the `executed`
            # flag reflects whether a real order actually fired -- a WEB entry signal
            # with executed=False then means "signalled but NOT bought" (live gate
            # off / no cash / past cutoff), which is exactly the case the operator
            # needs to see when a WEB signal produced no client buy.
        # REAL ORDERS -- two mutually-exclusive paths with a hard safety lock:
        #  * BACKTEST replay: only on HISTORICAL bars (is_last_bar False). In a
        #    JunZhi live/sim run the forming bar is is_last_bar=True, so a stray
        #    BACKTEST=True can NEVER fire a real order against the live account.
        #  * Live: three-AND (LIVE_TRADING + running + authorized) on the forming bar.
        do_bt = BACKTEST and not is_last
        # session guard: in LIVE only execute immediately during a tradeable phase
        # (continuous trading + the 14:55-15:00 final window). Post-close signals are
        # captured by the 14:55 final scan and replayed at the next pre-market auction.
        _phase = "am" if BACKTEST else _session_phase(drv.cfg)
        _guard = (not BACKTEST) and bool(drv.cfg.p("session_guard_enabled", SESSION_GUARD))
        _tradeable = (not _guard) or _tradeable_now(_phase)
        do_live = ((not BACKTEST) and LIVE_TRADING and drv.cfg.running
                   and drv.cfg.authorized and _tradeable)
        # backtest diagnostic: one compact line per simulated trading day so we
        # can see WHY there are (no) orders -- universe size, signal counts, mode.
        if BACKTEST and getattr(drv, "_bt_day", None) != day:
            drv._bt_day = day
            # tpos/tcash = BROKER-side testS holdings/cash (reflects order_shares
            # fills through the previous bar). If these stay 0 while EXEC fires,
            # order_shares isn't filling -> backtest account has no capital.
            # equity = cash + mark-to-market value of OPEN positions (includes
            # unrealized P&L of names still held at period end -> the TRUE return,
            # same basis as JunZhi's net-value curve; our cum_pnl is realized-only).
            _mv = 0.0
            for _p in positions:
                _mv += float(_p.get("market_value", 0.0) or 0.0)
            _eq = round(acc.get("available", 0.0) + _mv, 1)
            _log("BT day %s" % day, {"uni": len(universe), "held": len(held),
                 "ent": len(entry_signals), "raw_ent": getattr(drv, "_bt_raw", 0),
                 "block": getattr(drv, "_bt_block", ""),
                 "exit": len(exit_signals), "do_bt": do_bt,
                 "tpos": len(positions), "tcash": round(acc.get("available", 0.0), 1),
                 "equity": _eq, "ret%": round((_eq / BACKTEST_PRINCIPAL - 1.0) * 100.0, 2)})
        placed = set()
        if do_bt or do_live:
            try:
                placed = execute_signals(ContextInfo, drv, entry_signals, exit_signals,
                                         acc, positions, held, day) or set()
            except Exception as e:
                _log("execute_signals ERROR", repr(e))
        elif (not BACKTEST) and entry_signals and not (
                LIVE_TRADING and drv.cfg.running and drv.cfg.authorized):
            # live gate closed -> execute_signals never ran. Log WHY each signalled
            # buy did not trade, into the WEB trade record (status=failed + note).
            # (A gate that is OPEN but merely OUTSIDE a tradeable session is NOT a
            # failure here -> the 14:55 final scan queues those for the next auction.)
            if not LIVE_TRADING:
                _why = "gate_live"
            elif not drv.cfg.running:
                _why = "gate_running"
            else:
                _why = "gate_auth"
            for s in entry_signals:
                try:
                    _report_failed_entry(drv, s["symbol"], s.get("entry") or 0.0, 0,
                                         "GATE", _why, day)
                except Exception as e:
                    _log("failed_entry GATE ERROR", repr(e))
        elif ((not BACKTEST) and LIVE_TRADING and drv.cfg.running
              and drv.cfg.authorized and _phase in ("pre", "auction")
              and (entry_signals or exit_signals)
              and bool(drv.cfg.p("premarket_enabled", PREMARKET_ENABLED))):
            # 226: live gate OPEN but PRE-MARKET (before 09:30) -- e.g. the morning
            # startup rescan re-emits yesterday's closing-bar signals at ~08:5x.
            # NEVER order at an illegal time; route into the SAME-DAY call-auction
            # machinery instead (identical to the deferred next-day path): 09:15
            # guaranteed batch (stop-sell@limit-down / weight-9 buy@limit-up), 09:24
            # priced batch (revalidated + premium cap / FVG fallback), 09:30 chase
            # settle for anything the auction did not satisfy. 'gap' (09:25-09:30)
            # is intentionally NOT queued -> the 09:30 rescan chases it directly.
            try:
                _enqueue_deferred(drv, entry_signals, day)
                _enqueue_deferred_exit(drv, [s for s in exit_signals
                                             if s.get("side") == "sell"],
                                       positions, day)
            except Exception as e:
                _log("premarket enqueue ERROR", repr(e))
        # report entry signals now -> executed reflects whether a real buy fired
        # (False = signalled but not bought: live gate off / no cash / past cutoff).
        if not BACKTEST and entry_signals:
            _pend = getattr(drv, "_last_pending_sig", set()) or set()   # 220 pending-buy codes
            drv.comm.buffered_post("/signals", {"bar_time": bar_time,
                "signals": [{"symbol": s["symbol"], "name": s.get("name", ""),
                             "side": "buy",
                             "action": ("pending" if s["symbol"] in _pend else "entry"),
                             "reason": s.get("reason", ""),
                             "entry": s.get("entry"), "sl": s.get("sl"), "tp": s.get("tp"),
                             "atr": s.get("atr"), "bar_time": bar_time,
                             "executed": (s["symbol"] in placed) and (s["symbol"] not in _pend)}
                            for s in entry_signals]})

    if BACKTEST:
        return   # backtest: no positions push / heartbeat / server flush

    # ---- 14:54 MAIN-BOARD final scan -> SAME-DAY order (~14:55, continuous) --------------
    # 224: 15:00 is the close (market-close); a main-board (60/00) day's-last order must be submitted
    # DURING continuous trading. So at 14:54 we force a scan on the running 14:00-15:00 bar
    # (close proxy) and execute MAIN-BOARD entries/exits NOW (pm phase = tradeable = immediate
    # chase). Afterhours boards (688/300) are NOT traded here -- they wait for the real 15:00
    # close and route to the 15:05 fixed-price session below. Once/day, gated by the 3 locks.
    _fm_lo = _hhmm(drv.cfg.p("sess_final_main", SESS_FINAL_MAIN), _hhmm(SESS_FINAL_MAIN))
    _fm_hi = _hhmm(drv.cfg.p("sess_final_scan", SESS_FINAL_SCAN), _hhmm(SESS_FINAL_SCAN))
    if (not BACKTEST) and _fm_lo <= _now_hhmm() < _fm_hi \
            and drv._final_main_day != day \
            and bool(drv.cfg.p("premarket_enabled", PREMARKET_ENABLED)):
        drv._final_main_day = day
        if LIVE_TRADING and drv.cfg.running and drv.cfg.authorized:
            try:
                _pc = {p["symbol"]: float(p.get("avg_cost", 0.0) or 0.0)
                       for p in (positions or [])}
                _u, _ent, _exi, _tl = drv.scan_entries(ContextInfo, held, _pc)
                _mb_ent = [s for s in _ent if not _is_afterhours_board(s.get("symbol"))]
                _mb_exi = [s for s in _exi if not _is_afterhours_board(s.get("symbol"))]
                if _mb_ent or _mb_exi:
                    execute_signals(ContextInfo, drv, _mb_ent, _mb_exi, acc, positions, held, day)
                if _tl:
                    drv.comm.buffered_post("/signals", {"bar_time": bar_time, "signals": _tl})
                _log("FINAL 14:54 main scan",
                     {"mb_ent": len(_mb_ent), "mb_exit": len(_mb_exi)})
            except Exception as e:
                _log("final main scan ERROR", repr(e))

    # ---- 15:00 FINAL scan (60m bar just CLOSED) -> route the day's last signals --------
    # The 14:00-15:00 hourly bar closes at 15:00 = the day's last real signals. There is no
    # continuous trading after 15:00, so NOTHING is chased now. Instead we ROUTE by board:
    #   * STAR(688)/ChiNext(300) buys+sells -> the 15:05 after-hours fixed-price session
    #     (submitted at the close price, prType 49) -> filled SAME DAY.
    #   * main-board(60/00) buys -> next-day call auction; stop-loss sells -> next-day 09:15.
    # The next-day flush skips names already held/closed so any same-day fill self-clears.
    if (not BACKTEST) and _session_phase(drv.cfg) == "final" \
            and drv._final_scan_day != day \
            and bool(drv.cfg.p("premarket_enabled", PREMARKET_ENABLED)):
        drv._final_scan_day = day
        if LIVE_TRADING and drv.cfg.running and drv.cfg.authorized:
            try:
                _pc = {p["symbol"]: float(p.get("avg_cost", 0.0) or 0.0)
                       for p in (positions or [])}
                _u, _ent, _exi, _tl = drv.scan_entries(ContextInfo, held, _pc)
                _ah_on = bool(drv.cfg.p("afterhours_enabled", AFTERHOURS_ENABLED))
                # split by board: STAR/ChiNext -> after-hours queue; main board -> next-day
                _ah_ent = [s for s in _ent if _ah_on and _is_afterhours_board(s.get("symbol"))]
                _md_ent = [s for s in _ent if s not in _ah_ent]
                _ah_exi = [s for s in _exi if _ah_on and _is_afterhours_board(s.get("symbol"))]
                _md_exi = [s for s in _exi if s not in _ah_exi]
                drv._afterhours_entries = _ah_ent           # submitted at 15:05 (same day)
                drv._afterhours_exits = _ah_exi
                _enqueue_deferred(drv, _md_ent, day)         # main board -> next-day auction
                _enqueue_deferred_exit(drv, _md_exi, positions, day)
                if _tl:
                    drv.comm.buffered_post("/signals",
                                           {"bar_time": bar_time, "signals": _tl})
                _log("FINAL 15:00 scan",
                     {"ah_ent": len(_ah_ent), "ah_exit": len(_ah_exi),
                      "md_ent": len(_md_ent), "md_exit": len(_md_exi)})
            except Exception as e:
                _log("final scan ERROR", repr(e))

    # after-hours fixed-price submission (15:05, STAR/ChiNext) from handlebar too.
    try:
        _afterhours_tick(drv, ContextInfo)
    except Exception as e:
        _log("afterhours(handlebar) ERROR", repr(e))
    # shooting-star half-sell (~14:50) from handlebar too.
    try:
        _shooting_star_tick(drv, ContextInfo)
    except Exception as e:
        _log("shooting_star(handlebar) ERROR", repr(e))
    # tail-end idle cash reverse repo (14:55..14:59, opt-in via reverse_repo_enabled)
    try:
        _hhmm_now = int(time.strftime("%H%M"))
        _reverse_repo_tick(drv, ContextInfo, acc, day, _hhmm_now)
    except Exception as e:
        _log("reverse_repo(handlebar) ERROR", repr(e))
    # pre-market auction driver (09:15 guaranteed batch / 09:24 priced / 09:30 settle)
    try:
        _premarket_tick(drv, ContextInfo)
    except Exception as e:
        _log("premarket_tick(handlebar) ERROR", repr(e))

    # advance active price-chases EVERY tick (cancel+re-quote ~1s; not throttled by
    # the per-minute positions push). _advance_chases self-gates on chase_interval.
    try:
        _advance_chases(drv, ContextInfo)
    except Exception as e:
        _log("advance_chases ERROR", repr(e))
    # 220: advance plan tasks every tick alongside the chases.
    try:
        _advance_plans(drv, ContextInfo)
    except Exception as e:
        _log("advance_plans ERROR", repr(e))

    # report positions + account ~once per minute (live price / floating /
    # day P&L refresh; decoupled from the hourly entry scan).
    now = time.time()
    if now - drv.last_pos_push >= POS_PUSH_SEC:
        drv.last_pos_push = now
        try:
            _report_positions_account(ContextInfo, drv, positions, acc, bar_time, day)
        except Exception as e:
            _log("positions push ERROR", repr(e))
        try:
            _retry_sells(drv, ContextInfo, positions)
        except Exception as e:
            _log("sell retry ERROR", repr(e))
        # incremental: report today's NEW real broker fills (origin=broker). Dedup'd
        # by trade id so re-queries are cheap; keeps the trade record = actual fills.
        try:
            deals_today = query_deals(_acct())
            n = _post_fills(drv, deals_today)
            if n:
                _log("broker fills reported", {"new": n})
            # round ownership: open from today's strategy fills, close fully-cleared
            # positions. The server independently ends a round when its symbol drops
            # out of the full-replace positions push, so no extra report is needed here.
            _reconcile_ownership(drv, deals_today, positions)
        except Exception as e:
            _log("fills report ERROR", repr(e))

    # ---- heartbeat (throttled) ----
    if now - drv.last_hb >= HEARTBEAT_SEC:
        drv.last_hb = now
        try:
            _PROTECTIONS.sync_limits(drv.cfg)
            _PROTECTIONS.record_equity(acc.get("total_asset", 0.0), now=now)
        except Exception:
            pass
        snap = {"scanned": 0, "hits": 0, "positions": len(positions),
                "total_asset": acc.get("total_asset", 0.0),
                "available": acc.get("available", 0.0), "bar_time": bar_time}
        try:
            drv.heartbeat(ContextInfo, snap)
        except Exception as e:
            _log("heartbeat ERROR", repr(e))
        drv.comm.flush()
        _flush_logs()   # ship queued client logs to server (LAN debugging)


def _pool_weight(drv, code):
    """Pool weight (0~9) for code; default 5 when not in pool / unset."""
    pe = drv.cfg.pool_entry(code) or {}
    try:
        return int(pe.get("weight", 5))
    except Exception:
        return 5


def _pool_heat(drv, code):
    """Pool sector heat for code (daily-selection sector overlap); 0 when unknown.
    Same-weight internal priority: hotter sector = higher priority (buy first / keep on
    swap). Set server-side and shipped with each PoolEntry."""
    pe = drv.cfg.pool_entry(code) or {}
    try:
        return int(pe.get("heat", 0) or 0)
    except Exception:
        return 0


def _weight_swap_out(drv, ctx, cand_code, cand_sig, positions):
    """low-weight/low-profit rotation: a higher-weight pool candidate `cand_code` has a valid buy signal
    but no cash. Free room by selling the LOWEST-weight + LOWEST-profit non-keep
    holding whose weight is at least WEIGHT_SWAP_MIN_GAP below the candidate's AND
    whose P&L% is <= WEIGHT_SWAP_PROFIT_CEIL (don't dump winners). On success, sell it
    (chase) and remember the candidate so a later scan buys it once cash frees.
    Returns True if a swap-out sell was initiated. All under the live gate (caller)."""
    if BACKTEST or not bool(drv.cfg.p("weight_swap_enabled", WEIGHT_SWAP_ENABLED)):
        return False
    if cand_code in (getattr(drv, "_swap_pending", None) or {}):
        return False                                       # already arranging a swap for it
    cw = _pool_weight(drv, cand_code)
    gap = int(drv.cfg.p("weight_swap_min_gap", WEIGHT_SWAP_MIN_GAP))
    ceil_pct = float(drv.cfg.p("weight_swap_profit_ceil", WEIGHT_SWAP_PROFIT_CEIL))
    best = None
    for p in (positions or []):
        code = p.get("symbol")
        if not code or code == cand_code:
            continue
        if int(p.get("can_use_volume", 0) or 0) < 100:     # nothing T+1-free to sell
            continue
        pe = drv.cfg.pool_entry(code) or {}
        if pe.get("keep"):                                 # keep-locked -> never auto-swap
            continue
        w = _pool_weight(drv, code)
        if cw - w < gap:                                   # not enough conviction gap
            continue
        pnl_pct = float(p.get("profit_rate", 0.0) or 0.0) * 100.0
        if pnl_pct > ceil_pct:                             # protect a winner
            continue
        # victim priority: lowest weight -> coldest sector (heat) -> lowest profit,
        # so a same-weight cold-sector holding is swapped out before a hot-sector one.
        vheat = _pool_heat(drv, code) if bool(drv.cfg.p("heat_tiebreak_enabled", True)) else 0
        key = (w, vheat, pnl_pct)
        if best is None or key < best[0]:
            best = (key, p)
    if best is None:
        return False
    victim = best[1]; vcode = victim["symbol"]
    qty = (int(victim.get("can_use_volume", 0)) // 100) * 100
    if qty <= 0:
        return False
    px = _cur_price(ctx, vcode, victim.get("last_price") or 0.0)
    note = "weight_swap_out:for_%s" % cand_code.split(".")[0]
    _start_chase(drv, ctx, "sell", vcode, qty, px, note)
    if not BACKTEST and px > 0:
        drv._pending_sells[vcode] = {"ts": time.time(), "retries": 0}
    drv._swap_pending[cand_code] = {"entry": cand_sig.get("entry"),
                                    "sl": cand_sig.get("sl"),
                                    "reason": cand_sig.get("reason", "entry"),
                                    "weight": cw, "ts": time.time()}
    _log("WEIGHT SWAP %s -> %s" % (vcode, cand_code),
         {"victim_w": _pool_weight(drv, vcode), "cand_w": cw,
          "victim_pnl%": round(float(victim.get("profit_rate", 0.0) or 0.0) * 100.0, 2),
          "qty": qty})
    return True


def _process_swap_pending(drv, ctx, acc, held, day=""):
    """Buy the swap-in candidates whose swap-out sell has freed enough cash. Runs at
    the top of each entry scan. Drops entries that are now held, expired, or whose
    signal can no longer be funded within the age window."""
    if BACKTEST:
        return set()
    pend = getattr(drv, "_swap_pending", None)
    if not pend:
        return set()
    max_age = float(drv.cfg.p("weight_swap_max_age_sec", WEIGHT_SWAP_MAX_AGE))
    bought = set()
    for code in list(pend):
        st = pend[code]
        if code in held:                                  # swap completed elsewhere
            del pend[code]; continue
        if time.time() - st.get("ts", 0) > max_age:       # waited too long -> give up
            _report_failed_entry(drv, code, st.get("entry") or 0.0, 0, "SWAP",
                                 "weight_swap_expired", day)
            del pend[code]; continue
        price = st.get("entry") or _cur_price(ctx, code, 0.0)
        qty = _buy_qty(drv, code, price, st.get("sl"), acc)
        if qty <= 0:
            continue                                       # cash not freed yet -> keep waiting
        note = "weight_swap_in:%s" % (st.get("reason") or "entry")
        ref = _start_chase(drv, ctx, "buy", code, qty, price, note)
        if ref:
            bought.add(code)
            _log("WEIGHT SWAP-IN buy %s" % code, {"qty": qty, "px": price})
            del pend[code]
    return bought


def execute_signals(ctx, drv, entry_signals, exit_signals, acc, positions, held, day=""):
    """Real order execution for the full signal set (backtest replay or live).
    SELLS first (exits sized off ACTUAL broker holdings, 100%-fill priority),
    then BUYS (entries/adds sized by ratio vs program budget). Each order is
    price-capped (+/- exec_premium_pct) and sliced (place_order). 'as-actual':
    sells use can_use_volume; buys honour available cash. trail_stop adjusts are
    excluded upstream (not in exit_signals).
    BACKTEST: JunZhi's virtual account (testS) reports no positions even after
    fills, so we keep an internal fill book (drv._bt_book) to drive sells and the
    'already held' dedup, with T+1 (today's buy not sellable until next day). Live
    uses the real broker positions/held verbatim."""
    placed = set()                                       # entry codes that fired a real buy
    pending_sig = set()                                  # 220: codes signalled pending-buy (plan waits,
                                                         # not bought now) -> signal action=pending
    # LIVE price-chase: place a limit at cur +/-0.1, cancel+re-quote until filled or
    # +/-2% cap (see _start_chase/_advance_chases). BACKTEST + order_chase=off fall
    # back to place_order (opponent price + safe sell retry).
    chase_on = (not BACKTEST) and bool(drv.cfg.p("order_chase", True))
    if BACKTEST:
        book = getattr(drv, "_bt_book", None)
        if book is None:
            book = {}; drv._bt_book = book
        if getattr(drv, "_bt_book_day", None) != day:    # new day -> T+1 frees holdings
            drv._bt_book_day = day
            for b in book.values():
                b["avail"] = b.get("vol", 0)
        posmap = {c: {"can_use_volume": b.get("avail", 0), "volume": b.get("vol", 0)}
                  for c, b in book.items() if b.get("vol", 0) > 0}
        held = set(posmap.keys())                          # actual filled holdings
    else:
        posmap = {p["symbol"]: p for p in (positions or [])}
    # ----- exits (sell / add) first -----
    for s in exit_signals or []:
        code = s["symbol"]; side = s["side"]; price = s.get("price") or 0.0
        if price <= 0:
            continue
        if side == "sell":
            pos = posmap.get(code)
            can = int(pos.get("can_use_volume", 0)) if pos else 0
            if can <= 0:
                continue                                 # no real (T+1-free) position -> skip
            is_full = not bool(s.get("partial"))
            if s.get("partial"):                         # ATR move-stop = part of position
                pe = drv.cfg.pool_entry(code) or {}
                tr = pe.get("trail_ratio", None)
                tr = float(tr if tr is not None else drv.cfg.p("trail_ratio", 50)) / 100.0
                qty = normalize_order_qty(code, "sell", can * tr, full_close=False)
            else:
                qty = normalize_order_qty(code, "sell", can, full_close=True)  # preserves odd lots!
            if qty <= 0:
                continue
            note = "exit:%s" % (s.get("reason") or "close")
            if chase_on:
                _start_chase(drv, ctx, "sell", code, qty, price, note, full_close=is_full)
            else:
                res = place_order(ctx, _acct(), "sell", code, price, qty, drv.cfg, full_close=is_full)
                _report_order(drv, res, code, "sell", price, note)
                _bt_fill(drv, code, "sell", res)
                if not BACKTEST and res and any(r.get("ok") for r in res):
                    drv._pending_sells[code] = {"ts": time.time(), "retries": 0}  # arm retry
            _log("EXEC SELL %s" % code, {"qty": qty, "reason": s.get("reason"),
                 "px": price, "chase": chase_on})
        else:                                            # add (buy) on a held position
            if not s.get("gates_ok"):
                continue
            qty = _buy_qty(drv, code, price, s.get("sl"), acc)
            if qty <= 0:
                continue
            note = "add:%s" % (s.get("reason") or "add")
            if chase_on:
                _start_chase(drv, ctx, "buy", code, qty, price, note)
            else:
                res = place_order(ctx, _acct(), "buy", code, price, qty, drv.cfg)
                _report_order(drv, res, code, "buy", price, note)
                _bt_fill(drv, code, "buy", res)
            _log("EXEC ADD %s" % code, {"qty": qty, "px": price, "chase": chase_on})
    # ----- entries (buy) -----
    # Session guard (LIVE only): immediate entries are allowed in a TRADEABLE phase
    # (continuous trading + the 14:55-15:00 final window). Outside it, handlebar never
    # calls execute_signals for entries -> they are queued for the next auction. The
    # legacy no_order_after cutoff is subsumed by the 15:00 session close. In backtest
    # (replayed at arbitrary wall-clock) the session guard is a no-op: execute all.
    if BACKTEST or _tradeable_now(_session_phase(drv.cfg)):
        # weight-swap: first buy any candidates whose earlier swap-out sell freed cash
        if chase_on:
            try:
                placed |= _process_swap_pending(drv, ctx, acc, held, day)
            except Exception as e:
                _log("swap pending ERROR", repr(e))
        # buy priority under limited cash: higher weight first, then hotter sector
        # (same-weight internal priority = daily-selection sector heat, per config).
        if bool(drv.cfg.p("heat_tiebreak_enabled", True)):
            try:
                entry_signals = sorted(entry_signals or [],
                    key=lambda s: (_pool_weight(drv, s.get("symbol", "")),
                                   _pool_heat(drv, s.get("symbol", ""))),
                    reverse=True)
            except Exception:
                pass
        for s in entry_signals or []:
            code = s["symbol"]
            price = s.get("entry") or 0.0
            if code in held:                             # already holding -> entry skipped
                _report_failed_entry(drv, code, price, 0, "HELD", "held", day)
                continue
            qty = _buy_qty(drv, code, price, s.get("sl"), acc)
            if qty <= 0:                                 # sizing -> 0 lots
                # low-weight/low-profit rotation: a higher-weight candidate with no cash may free room by
                # selling the lowest-weight/lowest-profit holding (then buy next scan).
                swapped = False
                if chase_on:
                    try:
                        swapped = _weight_swap_out(drv, ctx, code, s, positions)
                    except Exception as e:
                        _log("weight_swap ERROR", repr(e))
                _report_failed_entry(drv, code, price, 0, "NOCASH",
                                     "no_cash->weight_swap" if swapped else "no_cash", day)
                continue
            note = "entry:%s" % (s.get("reason") or "entry")
            # 220 tiered entry: a 5-day-high buy is layered by FVG availability. The
            # immediate tranche (tier_now of the sized qty) is bought now; the remainder
            # becomes a PLAN that waits for a pullback to the FVG mid / near the 1H MA50
            # (see _advance_plans). A 52-week high with no FVG only records a signal + a
            # "needs manual confirm" order row and does NOT submit (awaits the WEB confirm).
            plan_kind = s.get("plan_kind")
            if plan_kind and not BACKTEST:               # plans are live-only (multi-day waits)
                if _has_active_plan(drv, code, "buy"):   # signal persists across bars -> no duplicate plan
                    placed.add(code)
                    continue
                if plan_kind == "manual_confirm":
                    _report_manual_confirm(drv, code, price, qty, s)
                    _add_plan(drv, {"code": code, "name": s.get("name", ""), "side": "buy",
                                    "kind": "manual_confirm", "qty": qty, "tier_now": 0.0,
                                    "is_52w": True, "fvg_source": "", "status": "confirm_wait",
                                    "note": "entry:%s|52w_no_fvg" % (s.get("reason") or "")})
                    pending_sig.add(code)                   # signalled (pending-buy), not bought
                    placed.add(code)                        # not re-scanned
                    _log("EXEC MANUAL-CONFIRM %s (52w no FVG)" % code, {"qty": qty, "px": price})
                    continue
                tier_now = float(s.get("tier_now") or 0.0)
                _pmid = float(s.get("wait_target") or 0)
                qn = (int(qty * tier_now) // 100) * 100     # immediate tranche (100-lot floor)
                qw = ((qty - qn) // 100) * 100              # waiting tranche -> plan
                if qn > 0:                                  # build the immediate tranche now
                    if chase_on:
                        _start_chase(drv, ctx, "buy", code, qn, price, note + "|tier_now")
                    else:
                        _res = place_order(ctx, _acct(), "buy", code, price, qn, drv.cfg)
                        _report_order(drv, _res, code, "buy", price, note + "|tier_now")
                if qw > 0 and _pmid > 0:                    # remainder waits as a plan
                    _add_plan(drv, {"code": code, "name": s.get("name", ""), "side": "buy",
                                    "kind": plan_kind, "qty": qw, "tier_now": tier_now,
                                    "target": _pmid, "stop": s.get("wait_stop"),
                                    "signal_high": s.get("signal_high") or price,
                                    "cancel_star": bool(s.get("cancel_star")),
                                    "is_52w": bool(s.get("is_52w_high")),
                                    "fvg_source": s.get("fvg_source", ""),
                                    "note": "entry:%s|wait" % (s.get("reason") or "")})
                    if qn <= 0:
                        pending_sig.add(code)               # full-wait -> signal is pending-buy
                placed.add(code)
                _log("EXEC TIERED %s" % code,
                     {"kind": plan_kind, "qn": qn, "qw": qw, "target": _pmid,
                      "tier_now": tier_now, "px": price})
                continue
            # Decision #8: a SUSPECT breakout candle waits for a pullback at the MSS
            # mid-range (chase mode only); otherwise the normal immediate chase.
            suspect = bool(s.get("suspect")) and s.get("mss_mid") and s.get("mss_hi") and s.get("mss_lo")
            if chase_on and suspect:
                cref = _start_pullback(drv, ctx, code, qty, s.get("mss_mid"),
                                       s.get("mss_hi"), s.get("mss_lo"), note)
                if cref:
                    placed.add(code)
                else:
                    _report_failed_entry(drv, code, price, qty, "REJ", "rejected", day)
            elif chase_on:
                cref = _start_chase(drv, ctx, "buy", code, qty, price, note)
                if cref:
                    placed.add(code)                     # order placed -> signal executed
                else:
                    _report_failed_entry(drv, code, price, qty, "REJ", "rejected", day)
            else:
                res = place_order(ctx, _acct(), "buy", code, price, qty, drv.cfg)
                _report_order(drv, res, code, "buy", price, note)
                _bt_fill(drv, code, "buy", res)
                if res and any(r.get("ok") for r in res):
                    placed.add(code)                     # real buy accepted -> signal executed
                else:                                    # passorder returned nothing/!ok
                    _report_failed_entry(drv, code, price, qty, "REJ", "rejected", day)
            _log("EXEC ENTRY %s" % code,
                 {"qty": qty, "px": price, "chase": chase_on, "suspect": bool(suspect)})
    else:
        # outside a tradeable session -> entries are not bought now (the 14:55 final
        # scan queues them for the next pre-market auction instead).
        for s in entry_signals or []:
            _report_failed_entry(drv, s["symbol"], s.get("entry") or 0.0, 0, "SESSION",
                                 "session_closed:next_auction", day)
    drv._last_pending_sig = pending_sig                  # 220: pending-buy codes for the signal post
    return placed


def _bt_fill(drv, code, side, res):
    """Update the BACKTEST internal fill book from a place_order result list
    (each {ref,qty,price,ok}). Buys add to total volume (weighted avg cost) but
    NOT to sellable 'avail' (T+1: today's buy frees next day at the new-day
    rollover). Sells reduce both AND realize round-trip P&L -> a self-contained
    backtest report ('BT TRADE' per close + cumulative), independent of whether
    JunZhi's editor shows fills. No-op live / on empty result."""
    if not BACKTEST or not res:
        return
    flt = [r for r in res if r.get("ok")]
    q = sum(int(r.get("qty", 0)) for r in flt)
    if q <= 0:
        return
    px = sum(float(r.get("price", 0)) * int(r.get("qty", 0)) for r in flt) / q
    book = getattr(drv, "_bt_book", None)
    if book is None:
        book = {}; drv._bt_book = book
    b = book.get(code) or {"vol": 0, "avail": 0, "cost": 0.0}
    if side == "buy":
        nv = b.get("vol", 0) + q
        b["cost"] = (b.get("cost", 0.0) * b.get("vol", 0) + px * q) / nv if nv else px
        b["vol"] = nv
    else:
        cost = b.get("cost", 0.0)
        sq = min(q, b.get("vol", 0))
        pnl = (px - cost) * sq                            # realized round-trip P&L
        b["vol"] = max(0, b.get("vol", 0) - q)
        b["avail"] = max(0, b.get("avail", 0) - q)
        drv._bt_realized = getattr(drv, "_bt_realized", 0.0) + pnl
        drv._bt_trades = getattr(drv, "_bt_trades", 0) + 1
        if pnl > 0:
            drv._bt_wins = getattr(drv, "_bt_wins", 0) + 1
        pct = (px / cost - 1.0) * 100.0 if cost > 0 else 0.0
        ret = drv._bt_realized / BACKTEST_PRINCIPAL * 100.0
        _log("BT TRADE %s" % code, {"pct": round(pct, 2), "pnl": round(pnl, 1),
             "buy": round(cost, 3), "sell": round(px, 3), "q": sq,
             "cum_pnl": round(drv._bt_realized, 1), "ret%": round(ret, 2),
             "trades": drv._bt_trades, "wins": getattr(drv, "_bt_wins", 0)})
    book[code] = b


def _buy_power(drv, acc, code=None, ctx=None, reserve=True):
    """Cash the sizing may actually spend on a BUY.
    - Normal STOCK account: plain available cash.
    - CREDIT account with 'use_margin_financing' ON: financing buy-able cash counts,
      so a financed buy (opType 27) can use the credit line, not just settled cash.
      Use the broker's own figures (authoritative; don't reverse-engineer from margin):
        buy_cash = max(purchasing_power, collateral_buyable + financing_buyable)
      When `code` is given and it's NOT margin-eligible, financing can't fund it ->
      collateral/cash only. Falls back to plain cash if the broker reports nothing.
    - reserve=True (SYSTEM/strategy buys): subtract the WEB-configured quota that must
      be kept for manual operations -- 'reserve_cash' off own cash, 'reserve_financing'
      off financing power. reserve=False (manual WEB orders) ignores the reserve so the
      operator can spend the whole balance. Reserves never push buy power below 0."""
    avail = acc.get("available", 0.0) or 0.0
    margin_on = bool(drv.cfg.p("use_margin_financing", False)) if drv and drv.cfg else False
    r_cash = float(drv.cfg.p("reserve_cash", 0) or 0) if (drv and drv.cfg and reserve) else 0.0
    r_fin = float(drv.cfg.p("reserve_financing", 0) or 0) if (drv and drv.cfg and reserve) else 0.0
    if ACCOUNT_TYPE != 1 or not margin_on:
        return max(0.0, avail - r_cash)
    fin = acc.get("fin_enbuy", 0.0) or 0.0          # financing buy-able cash (broker)
    if fin <= 0:                                     # this broker: fin_enbuy is DBL_MAX->0;
        fin = acc.get("fin_quota", 0.0) or 0.0       # real usable financing = FinEnableQuota
    assure = acc.get("assure_enbuy", 0.0) or 0.0    # collateral buy-able (own; 0 if sentinel)
    power = acc.get("purchasing_power", 0.0) or 0.0  # broker total purchasing power (0 if unfilled)
    # financing only applies to margin-eligible targets (e.g. 300420 is NOT financeable
    # -> financing can't fund it, only cash).
    fin_usable = fin
    if code is not None and not _margin_eligible(ctx, code):
        fin_usable = 0.0
    fin_usable = max(0.0, fin_usable - r_fin)        # keep financing reserve for manual
    own = max(0.0, max(assure, avail) - r_cash)      # own-money buy-able minus cash reserve
    computed = own + fin_usable
    # purchasing_power is a broker total (cash+financing); apply BOTH reserves to it.
    power_net = max(0.0, power - r_cash - r_fin)
    best = max(power_net, computed)
    if best != best or best > 1e15:                  # NaN / DBL_MAX-leak guard (never overflow server)
        best = max(0.0, avail - r_cash)
    # never below plain cash-minus-reserve (so a mis-reported 0 can't block a normal buy).
    return best if best > 0 else max(0.0, avail - r_cash)


def _buy_qty(drv, code, price, sl, acc, reserve=True):
    """Shares to buy (100-lot) by per-stock ratio sizing, capped by per-stock
    amount, program budget and available cash. reserve=True keeps the WEB-configured
    manual-reserve quota untouched (system buys); manual WEB orders pass reserve=False."""
    if not price or price <= 0:
        return 0
    total = acc.get("total_asset", 0.0) or 0.0
    avail = acc.get("available", 0.0) or 0.0
    buy_cash = _buy_power(drv, acc, code, reserve=reserve)   # CREDIT+margin: includes financing power; minus reserve
    # BACKTEST: in real backtest mode query_account(testS) returns real cash, so
    # the normal config-driven sizing below applies (per_stock_capital_ratio cap +
    # per_stock_risk_ratio + available cash). Only fall back to the theoretical
    # principal if the query is somehow empty.
    if BACKTEST and (total <= 0 or avail <= 0):
        base = getattr(drv, "_bt_capital", 0) or BACKTEST_PRINCIPAL
        total = total or base
        avail = avail or base
        buy_cash = buy_cash or base
    basis = total if drv.cfg.p("sizing_basis", "total") == "total" else avail
    prog_ratio = float(drv.cfg.p("program_use_ratio", 100)) / 100.0
    cap_limit = drv.cfg.capital_limit
    budget = cap_limit if cap_limit > 0 else basis * prog_ratio
    pe = drv.cfg.pool_entry(code)
    per_amt = basis * _per_stock_alloc_ratio(drv.cfg, price, sl, pe)
    if pe:
        mpa = float(pe.get("max_position_amount", 0) or 0)
        if mpa > 0:
            per_amt = min(per_amt, mpa)
    per_amt = min(per_amt, budget, buy_cash)
    if per_amt <= 0:
        return 0
    return normalize_order_qty(code, "buy", per_amt / price)


def _report_order(drv, res, code, side, ref_price, note_key=None):
    """Best-effort order report to the C# server (skipped in BACKTEST -> JunZhi's
    own backtest page shows positions/fills; avoids per-bar HTTP slowdown).
    note_key = the strategy-operation reason (e.g. 'entry:swing_choch',
    'exit:ma_stop', 'add:add') -> shows in the WEB trade record's operation column
    so every order says WHAT the strategy did and WHY; sliced orders append ' #i/n'."""
    if BACKTEST or not res:
        return
    nm = ""
    try:
        nm = stock_name(None, code)
    except Exception:
        pass
    now = int(time.time() * 1000)
    n = len(res)

    def _note(i):
        base = note_key or ("slice" if n > 1 else None)
        if base is None:
            return None
        return base + ((" #%d/%d" % (i + 1, n)) if n > 1 else "")
    orders = [{"order_ref": r["ref"], "symbol": code, "name": nm, "side": side,
               "price": r["price"], "volume": r["qty"],
               "status": "submitted" if r["ok"] else "rejected",
               "order_time": now, "note": _note(i),
               "order_sysid": r.get("order_sysid", "")}
              for i, r in enumerate(res)]
    # A strategy BUY opens/continues a round -> the stock is a strategy trade from now
    # until the broker position fully closes (manual add/reduce in between is ignored).
    if side == "buy" and any(r.get("ok") for r in res):
        sid = next((r.get("order_sysid") for r in res if r.get("order_sysid")), "")
        _mark_owned(drv, code, sid, "order")
    try:
        drv.comm.buffered_post("/orders", {"orders": orders})
    except Exception:
        pass


def _retry_sells(drv, ctx, positions):
    """Re-submit SELLS that did not fill (opt-in cfg.order_retry). SAFE by construction:
    sized off can_use_volume, which the broker drops to 0 while a sell is pending OR
    filled and restores to >0 ONLY if the order was canceled/rejected -> re-selling
    can_use_volume can never double-sell. (Buy non-fills freeze cash, not shares, so
    they are NOT auto-resubmitted here; the H1 rescan re-emits a still-valid entry.)"""
    if BACKTEST or not drv._pending_sells:
        return
    if not (LIVE_TRADING and drv.cfg.running and drv.cfg.authorized):
        return
    if not bool(drv.cfg.p("order_retry", False)):
        return
    wait = float(drv.cfg.p("order_retry_sec", 90))
    maxr = int(drv.cfg.p("order_retry_max", 1))
    now = time.time()
    pmap = {p["symbol"]: p for p in (positions or [])}
    for code in list(drv._pending_sells):
        st = drv._pending_sells[code]
        if now - st["ts"] < wait:
            continue
        pos = pmap.get(code)
        avail = int(pos.get("can_use_volume", 0) or 0) if pos else 0
        px = float(pos.get("last_price", 0.0) or 0.0) if pos else 0.0
        if avail < 100 or px <= 0:            # filled / still frozen (pending) -> nothing safe to do
            del drv._pending_sells[code]
            continue
        if st["retries"] >= maxr:
            _log("sell retry exhausted %s" % code, {"avail": avail})
            del drv._pending_sells[code]
            continue
        qty = (avail // 100) * 100
        res = place_order(ctx, _acct(), "sell", code, px, qty, drv.cfg)
        _report_order(drv, res, code, "sell", px, "exit:retry")
        st["retries"] += 1; st["ts"] = now
        _log("SELL RETRY %s" % code, {"qty": qty, "px": px, "try": st["retries"]})


# ---- price-chase order state machine (active limit chase, buy & sell) --------
def _report_chase_order(drv, ref, code, side, price, vol, status, note,
                        fill_vol=0, fill_px=0.0, order_sysid=""):
    """Report/update the SINGLE WEB trade-record row for a chase (stable order_ref ->
    server ON DUPLICATE updates status/price/fill/note in place). origin=self."""
    if BACKTEST:
        return
    nm = ""
    try:
        nm = stock_name(None, code)
    except Exception:
        pass
    now = int(time.time() * 1000)
    o = {"order_ref": ref, "symbol": code, "name": nm, "side": side,
         "price": round(float(price or 0), 3), "volume": int(vol or 0),
         "status": status, "order_time": now, "origin": "self", "note": note,
         "order_sysid": str(order_sysid or "")}
    # any strategy BUY (chase / pullback / auction / re-quote) opens/continues the
    # stock's round -> a strategy trade until the broker position fully closes.
    if side == "buy" and status not in ("rejected", "canceled", "cancelled"):
        _mark_owned(drv, code, order_sysid or "", "chase")
    if fill_vol and fill_vol > 0:
        o["fill_volume"] = int(fill_vol)
        o["fill_price"] = round(float(fill_px or price or 0), 3)
        o["fill_time"] = now
    try:
        drv.comm.buffered_post("/orders", {"orders": [o]})
    except Exception:
        pass


def _start_chase(drv, ctx, side, code, qty, ref_price, note, full_close=False):
    """Begin an adaptive price-chase limit order within +/-2% cage & board limits.
    Returns the chase ref (= WEB order_ref) or None."""
    qty = normalize_order_qty(code, side, qty, full_close=full_close)
    if BACKTEST or qty <= 0:
        return None
    accid = _acct()
    start = _cur_price(ctx, code, ref_price)
    if start <= 0:
        start = float(ref_price or 0)
    if start <= 0:
        _log("chase no price %s" % code, {}); return None
    prem = float(drv.cfg.p("chase_premium_pct", CHASE_PREMIUM * 100)) / 100.0
    tick = compute_chase_step(start, drv.cfg)
    lu, ld = _limit_prices(code, _prev_close_of(ctx, drv, code))
    if side == "buy":
        bound = round(start * (1.0 + prem), 2)
        if lu > 0:
            bound = min(bound, lu)
        px = min(round(start + tick, 2), bound)
    else:
        bound = round(start * (1.0 - prem), 2)
        if ld > 0:
            bound = max(bound, ld)
        px = max(round(start - tick, 2), bound)
    oid, px, ok = _place_limit(ctx, accid, side, code, px, qty, drv.cfg, full_close=full_close)
    ts = int(time.time() * 1000)
    ref = "CH-%s-%s-%d" % (code.split(".")[0], side, ts)
    if not ok:
        _report_chase_order(drv, ref, code, side, px, qty, "rejected", note)
        return ref
    _report_chase_order(drv, ref, code, side, px, qty, "submitted", note, order_sysid=oid or "")
    if oid is None:
        # placed but untrackable -> do NOT chase (re-quoting could double-fill)
        _log("CHASE untracked %s %s" % (side, code), {"px": px, "qty": qty})
        return ref
    drv._chases[ref] = {"code": code, "side": side, "qty_total": qty, "start": start,
                        "bound": bound, "tick": tick, "order_id": oid,
                        "placed": time.time(), "tries": 1, "note": note,
                        "ref": ref, "last_px": px, "full_close": bool(full_close)}
    _log("CHASE START %s %s" % (side, code),
         {"qty": qty, "px": px, "start": start, "bound": bound, "oid": oid})
    return ref


def _nearest_bull_fvg_below(ieng, px):
    """Nearest UNFILLED bull FVG whose band sits below `px` (an entry at a new high).
    A bull FVG is an unfilled demand band [btm, top] (top=low[0] > btm=high[2]) left below
    price by an up-displacement. Returns (top, btm) of the closest one under px (highest
    top < px = shallowest pullback), or None. `ieng` may be None (ICT off) -> None."""
    best = None
    try:
        for f in (getattr(ieng, "bull_fvgs", None) or []):
            if not getattr(f, "active", True):
                continue
            top = float(getattr(f, "top", 0.0) or 0.0)
            btm = float(getattr(f, "btm", 0.0) or 0.0)
            if top <= 0.0 or btm <= 0.0 or top >= px:      # gap must be fully below entry
                continue
            if best is None or top > best[0]:
                best = (top, btm)
    except Exception:
        return None
    return best


def _fvg_mid(cfg, fvg):
    """220 pullback target for a bull FVG band (top, btm): the MID (top+btm)/2 by
    default, or the top edge if fvg_mid_entry is turned off. fvg = (top, btm), top>btm."""
    top = float(fvg[0]); btm = float(fvg[1])
    if bool(cfg.p("fvg_mid_entry", FVG_MID_ENTRY)):
        return round((top + btm) / 2.0, 3)
    return round(top, 3)


def _day_bull_fvg_below(d1_bars, d1_times, px):
    """Nearest UNFILLED DAILY bull FVG below px. Builds a throwaway ICTEngine over the
    daily bars (same warmup pattern as _bull_fvg_top). Returns (top, btm) or None. The
    live ieng only runs on 60m, so the daily FVG needs its own pass."""
    try:
        if not d1_bars or len(d1_bars) < 30 or not px or px <= 0:
            return None
        eng = ICTEngine()
        for i, (o, h, l, c) in enumerate(d1_bars):
            t = _coerce_bartime(d1_times[i]) if (d1_times and i < len(d1_times)) else i
            eng.warmup_bar(o, h, l, c, t)
        eng.finish_warmup()
        return _nearest_bull_fvg_below(eng, px)
    except Exception:
        return None


def _tier_plan(cfg, epx, d1_bars, dfvg, hfvg, ma50):
    """220 tiered-entry decision for a buy signal at price epx. A 5-DAY-HIGH breakout
    is layered by FVG availability; the remainder waits (as a plan) for a pullback:
      * DAILY FVG present  -> full wait to the daily-FVG mid (tier_now 0); a shooting-
                              star on the SIGNAL DAY cancels it (cancel_star).
      * 1H FVG present     -> build tier_hfvg_now (1/3) now, rest waits to the 1H-FVG mid.
      * no FVG (not 52w)   -> build tier_ma50_now (1/2) now, rest waits near the 1H MA50.
      * 52-week high + FVG -> full wait to that FVG mid (no immediate tranche).
      * 52-week high + none-> manual_confirm (signal + order row only, NOT submitted).
    Returns {kind,tier_now,target,stop,fvg_source,is_52w,cancel_star} or None (not a
    5-day-high breakout / feature off / undecidable -> normal buy). dfvg/hfvg=(top,btm)."""
    if not bool(cfg.p("five_day_high_tiered", FIVE_DAY_HIGH_ENABLED)):
        return None
    if not epx or epx <= 0 or not d1_bars:
        return None
    n5 = int(cfg.p("five_day_lookback", FIVE_DAY_LOOKBACK))
    n52 = int(cfg.p("week52_lookback", WEEK52_LOOKBACK))
    highs = [float(b[1]) for b in d1_bars]                  # daily highs (exclude forming last)
    prior5 = highs[-(n5 + 1):-1] if len(highs) > n5 else (highs[:-1] or highs)
    if not prior5 or epx < max(prior5):                     # not a 5-day-high breakout -> normal buy
        return None
    prior52 = highs[-(n52 + 1):-1] if len(highs) > n52 else (highs[:-1] or highs)
    is_52w = bool(prior52) and epx >= max(prior52)
    near = float(cfg.p("ma50_near_pct", MA50_NEAR_PCT))
    if dfvg:                                                # DAILY FVG -> full wait (case 1)
        return {"kind": "dfvg", "tier_now": 0.0, "target": _fvg_mid(cfg, dfvg),
                "stop": round(float(dfvg[1]), 3), "fvg_source": "day",
                "is_52w": is_52w, "cancel_star": True}
    if hfvg:                                                # 1H FVG -> 1/3+2/3 (case 2); 52w -> full wait
        tier = 0.0 if is_52w else float(cfg.p("tier_hfvg_now", TIER_HFVG_NOW))
        return {"kind": "hfvg", "tier_now": tier, "target": _fvg_mid(cfg, hfvg),
                "stop": round(float(hfvg[1]), 3), "fvg_source": "1h",
                "is_52w": is_52w, "cancel_star": False}
    if is_52w:                                              # 52-week high + NO FVG -> manual confirm
        return {"kind": "manual_confirm", "tier_now": 0.0, "target": None, "stop": None,
                "fvg_source": "", "is_52w": True, "cancel_star": False}
    if ma50 and ma50 > 0:                                   # 5-day high, no FVG -> 1/2 + MA50 wait (case 3)
        return {"kind": "ma50", "tier_now": float(cfg.p("tier_ma50_now", TIER_MA50_NOW)),
                "target": round(ma50 * (1.0 + near), 3), "stop": round(ma50 * (1.0 - near), 3),
                "fvg_source": "ma50", "is_52w": False, "cancel_star": False}
    return None                                             # no MA50 available -> normal buy


def _start_pullback(drv, ctx, code, qty, mid, mss_hi, mss_lo, note):
    """Decision #8 (ICT + SMC): on a SUSPECT breakout candle (long upper wick or big
    bearish body) rest a BUY limit at the MSS mid-range and WAIT for a pullback
    instead of chasing. _advance_chases then resolves it (mode='pullback'):
      - filled at mid               -> got the discounted entry, done;
      - price clears mss_hi         -> momentum confirmed: cancel the mid limit and
                                       convert to a full price chase (buy now);
      - price breaks below mss_lo   -> structure void: cancel + give up (suspect_abandon);
      - waited too long             -> cancel + give up (suspect_timeout).
    Returns the WEB order_ref or None."""
    qty = (int(qty) // 100) * 100
    if BACKTEST or qty <= 0 or not mid or mid <= 0:
        return None
    accid = _acct()
    px = round(float(mid), 2)
    oid, px, ok = _place_limit(ctx, accid, "buy", code, px, qty, drv.cfg)
    ts = int(time.time() * 1000)
    ref = "PB-%s-buy-%d" % (code.split(".")[0], ts)
    if not ok:
        _report_chase_order(drv, ref, code, "buy", px, qty, "rejected", note)
        return ref
    _report_chase_order(drv, ref, code, "buy", px, qty, "submitted", note)
    if oid is None:
        _log("PULLBACK untracked %s" % code, {"px": px})
        return ref
    tick = float(drv.cfg.p("chase_tick", CHASE_TICK))
    drv._chases[ref] = {"code": code, "side": "buy", "qty_total": qty, "start": px,
                        "bound": px, "tick": tick, "order_id": oid,
                        "placed": time.time(), "tries": 1, "note": note,
                        "ref": ref, "last_px": px, "mode": "pullback",
                        "mss_hi": round(float(mss_hi), 3),
                        "mss_lo": round(float(mss_lo), 3)}
    _log("PULLBACK START %s" % code,
         {"qty": qty, "mid": px, "hi": mss_hi, "lo": mss_lo})
    return ref


def _advance_chases(drv, ctx):
    """Per tick/timer: poll each chase; on fill -> done; ~1s unfilled -> cancel +
    re-quote remaining at new cur +/-0.1 (capped); at cap / max tries -> cancel +
    give up (chase_unfilled). Cancel-before-replace + remaining-only -> no double."""
    if BACKTEST or not drv._chases:
        return
    if not (LIVE_TRADING and drv.cfg.running and drv.cfg.authorized):
        return
    if not bool(drv.cfg.p("order_chase", True)):
        return
    accid = _acct()
    interval = max(1.0, float(drv.cfg.p("chase_interval_sec", CHASE_INTERVAL)))
    maxtries = max(1, int(drv.cfg.p("chase_max_tries", CHASE_MAX_TRIES)))
    _COMPLIANCE.sync_limits(drv.cfg)
    now = time.time()
    for ref in list(drv._chases):
        ch = drv._chases[ref]
        oid = ch.get("order_id")
        st, traded, avgpx = _order_status(accid, oid)
        if st == _ORD_ST_FILLED or (traded > 0 and traded >= ch["qty_total"]):
            _report_chase_order(drv, ref, ch["code"], ch["side"], ch["last_px"],
                                ch["qty_total"], "filled", ch["note"],
                                traded or ch["qty_total"], avgpx or ch["last_px"])
            _log("CHASE FILLED %s %s" % (ch["side"], ch["code"]),
                 {"traded": traded, "px": avgpx})
            del drv._chases[ref]; continue
        # stepped backoff (e.g. 3s -> 4.5s -> 6s -> 7.5s) to stay compliant with rapid-cancel rules
        wait_sec = interval if ch.get("mode") == "pullback" else min(interval * (1.0 + 0.5 * max(0, ch.get("tries", 1) - 1)), 20.0)
        if now - ch["placed"] < wait_sec:
            continue
        # ---- SUSPECT-candle pullback watch (decision #8) ----
        if ch.get("mode") == "pullback":
            cur = _cur_price(ctx, ch["code"], ch["last_px"])
            if cur > 0 and cur >= ch["mss_hi"]:
                # momentum: price cleared the suspect-candle high -> cancel the resting
                # mid limit and convert to a full price chase (buy now).
                _cancel_order(ctx, accid, oid)
                st2, tr2, ax2 = _order_status(accid, oid)
                traded = max(traded, tr2); avgpx = ax2 or avgpx
                left = normalize_order_qty(ch["code"], "buy", ch["qty_total"] - traded)
                if left <= 0:
                    _report_chase_order(drv, ref, ch["code"], "buy", ch["last_px"],
                                        ch["qty_total"], "filled", ch["note"],
                                        traded, avgpx or ch["last_px"])
                    del drv._chases[ref]; continue
                prem = float(drv.cfg.p("chase_premium_pct", CHASE_PREMIUM * 100)) / 100.0
                start = cur; bound = round(start * (1.0 + prem), 2)
                step_px = compute_chase_step(start, drv.cfg)
                nx = min(round(start + step_px, 2), bound)
                noid, npx, ok = _place_limit(ctx, accid, "buy", ch["code"], nx, left, drv.cfg, is_chase_requote=True)
                if not ok or noid is None:
                    _report_chase_order(drv, ref, ch["code"], "buy", npx, ch["qty_total"],
                                        "submitted" if ok else "rejected", ch["note"],
                                        traded, avgpx)
                    del drv._chases[ref]; continue
                ch["mode"] = "chase"; ch["order_id"] = noid; ch["placed"] = now
                ch["tries"] = 1; ch["last_px"] = npx; ch["start"] = start; ch["bound"] = bound
                _report_chase_order(drv, ref, ch["code"], "buy", npx, ch["qty_total"],
                                    "submitted", ch["note"], traded, avgpx)
                _log("PULLBACK->CHASE %s" % ch["code"], {"px": npx, "hi": ch["mss_hi"]})
                continue
            if cur > 0 and cur <= ch["mss_lo"]:
                # structure void -> abandon the pending entry (decision #8)
                _cancel_order(ctx, accid, oid)
                _report_chase_order(drv, ref, ch["code"], "buy", ch["last_px"],
                                    ch["qty_total"], "rejected", "suspect_abandon")
                _log("PULLBACK ABANDON %s" % ch["code"], {"low": ch["mss_lo"], "cur": cur})
                del drv._chases[ref]; continue
            # neither trigger -> keep the mid limit resting; bound the total wait
            ch["tries"] = ch.get("tries", 1) + 1
            ch["placed"] = now
            if ch["tries"] >= int(drv.cfg.p("pullback_max_polls", 120)):
                _cancel_order(ctx, accid, oid)
                _report_chase_order(drv, ref, ch["code"], "buy", ch["last_px"],
                                    ch["qty_total"], "rejected", "suspect_timeout")
                _log("PULLBACK TIMEOUT %s" % ch["code"], {"tries": ch["tries"]})
                del drv._chases[ref]; continue
            continue
        if not _COMPLIANCE.can_cancel_for_chase():
            _log("CHASE HOLD (compliance cancel cap) %s %s" % (ch["side"], ch["code"]),
                 {"tries": ch["tries"], "oid": oid})
            ch["placed"] = now
            continue
        # cancel current, re-read fills (may have filled during the wait/cancel)
        _cancel_order(ctx, accid, oid)
        st2, traded2, avgpx2 = _order_status(accid, oid)
        traded = max(traded, traded2); avgpx = avgpx2 or avgpx
        is_full = bool(ch.get("full_close", False))
        left = normalize_order_qty(ch["code"], ch["side"], ch["qty_total"] - traded, full_close=is_full)
        if left <= 0:
            _report_chase_order(drv, ref, ch["code"], ch["side"], ch["last_px"],
                                ch["qty_total"], "filled", ch["note"],
                                traded, avgpx or ch["last_px"])
            del drv._chases[ref]; continue
        cur = _cur_price(ctx, ch["code"], ch["last_px"])
        step_px = compute_chase_step(cur, drv.cfg)
        if ch["side"] == "buy":
            want = round(cur + step_px, 2); nx = min(want, ch["bound"]); capped = want >= ch["bound"]
        else:
            want = round(cur - step_px, 2); nx = max(want, ch["bound"]); capped = want <= ch["bound"]
        at_bound = abs(ch["last_px"] - ch["bound"]) < 0.005
        if (capped and at_bound) or ch["tries"] >= maxtries:
            # tried the +/-2% cap already (or hit safety) -> give up, record unfilled
            _report_chase_order(drv, ref, ch["code"], ch["side"], ch["last_px"],
                                ch["qty_total"], "rejected", "chase_unfilled", traded, avgpx)
            _log("CHASE GIVEUP %s %s" % (ch["side"], ch["code"]),
                 {"tries": ch["tries"], "left": left, "bound": ch["bound"]})
            del drv._chases[ref]; continue
        noid, npx, ok = _place_limit(ctx, accid, ch["side"], ch["code"], nx, left, drv.cfg,
                                     full_close=is_full, is_chase_requote=True)
        if not ok or noid is None:
            # re-quote placed but untrackable (or failed) -> stop tracking (the old
            # order is already canceled; leave the new one as one-shot, no double)
            _report_chase_order(drv, ref, ch["code"], ch["side"], npx, ch["qty_total"],
                                "submitted" if ok else "rejected", ch["note"], traded, avgpx)
            del drv._chases[ref]; continue
        ch["order_id"] = noid; ch["placed"] = now; ch["tries"] += 1; ch["last_px"] = npx
        _report_chase_order(drv, ref, ch["code"], ch["side"], npx, ch["qty_total"],
                            "submitted", ch["note"], traded, avgpx)
        _log("CHASE REQUOTE %s %s" % (ch["side"], ch["code"]),
             {"px": npx, "left": left, "try": ch["tries"]})


def _report_failed_entry(drv, code, price, qty, key, note, day=""):
    """Record an entry signal that did NOT trade as a 'failed' BUY in the trade log
    (status=rejected -> excluded from P&L), with the reason in `note`, so the WEB
    trade record shows WHY a WEB signal produced no client buy (e.g. live gate off,
    no cash, already held, past cutoff). Dedup'd per (code, day, reason) so a signal
    persisting across bars logs one row per reason per day, not one per scan."""
    if BACKTEST:
        return
    d = day or time.strftime("%Y%m%d")
    nm = ""
    try:
        nm = stock_name(None, code)
    except Exception:
        pass
    ref = "FAIL-%s-%s-%s" % (code.split(".")[0], d, key)
    if ref in drv._reported_fills:
        return                                            # already logged this reason today
    drv._reported_fills.add(ref)
    try:
        drv.comm.buffered_post("/orders", {"orders": [{
            "order_ref": ref, "symbol": code, "name": nm, "side": "buy",
            "price": round(float(price or 0), 3), "volume": int(qty or 0),
            "status": "rejected", "order_time": int(time.time() * 1000),
            "origin": "self", "note": note}]})
    except Exception:
        pass


def _report_manual_confirm(drv, code, price, qty, s):
    """220: a 52-week-high buy with NO FVG records a 'needs manual confirm' order row
    (status=pending, note=manual_confirm) that is NOT submitted -- the WEB operator either
    confirms (-> _confirm_plan buys) or cancels the plan. Order_ref is stable per code+day
    so a persisting signal logs one row, not one per scan."""
    if BACKTEST:
        return
    nm = s.get("name", "")
    try:
        nm = nm or stock_name(None, code)
    except Exception:
        pass
    ref = "MC-%s-%s" % (code.split(".")[0], time.strftime("%Y%m%d"))
    if ref in drv._reported_fills:
        return
    drv._reported_fills.add(ref)
    try:
        drv.comm.buffered_post("/orders", {"orders": [{
            "order_ref": ref, "symbol": code, "name": nm, "side": "buy",
            "price": round(float(price or 0), 3), "volume": int(qty or 0),
            "status": "pending", "order_time": int(time.time() * 1000),
            "origin": "self", "note": "manual_confirm"}]})
    except Exception:
        pass


def _past_cutoff(hhmm):
    try:
        h, m = hhmm.split(":")
        now = time.localtime()
        return (now.tm_hour, now.tm_min) >= (int(h), int(m))
    except Exception:
        return False


# =====================================================================
# 13. TRADING-SESSION / PRE-MARKET TIMING + DEFERRED-AUCTION QUEUE
# =====================================================================
def _now_hhmm():
    """Current local wall-clock as an HHMM int (e.g. 09:35 -> 935). LIVE only."""
    t = time.localtime()
    return t.tm_hour * 100 + t.tm_min


def _hhmm(s, default=0):
    """'14:55' / '1455' / 1455 -> 1455 int. Tolerant; returns default on junk."""
    try:
        return int(str(s).replace(":", "").strip())
    except Exception:
        return default


def _session_phase(cfg=None, hm=None):
    """Classify the current trading session from the wall-clock HHMM:
      'pre'     < auction_open                 (before 09:15)
      'auction' [auction_open, auction_end)    (09:15-09:25 call auction; no cancels)
      'gap'     [auction_end, cont_open)       (09:25-09:30)
      'am'      [cont_open, am_end)            (09:30-11:30 continuous)
      'noon'    [am_end, pm_open)             (11:30-13:00 lunch)
      'pm'      [pm_open, final_scan)         (13:00-15:00 continuous)
      'final'   [final_scan, afterhours)      (15:00-15:05 -> day's last signals produced)
      'afterhours' [afterhours, afterhours_end) (15:05-15:30 -> STAR/ChiNext fixed-price @ close)
      'after'   >= afterhours_end             (15:30+; done for the day)
    Boundaries are cfg.p()-overridable; defaults are the module SESS_* constants."""
    def b(key, dflt):
        return _hhmm(cfg.p(key, dflt) if cfg is not None else dflt, _hhmm(dflt))
    ao = b("sess_auction_open", SESS_AUCTION_OPEN)
    ae = b("sess_auction_end", SESS_AUCTION_END)
    co = b("sess_cont_open", SESS_CONT_OPEN)
    ame = b("sess_am_end", SESS_AM_END)
    po = b("sess_pm_open", SESS_PM_OPEN)
    fs = b("sess_final_scan", SESS_FINAL_SCAN)
    ah = b("sess_afterhours", SESS_AFTERHOURS)
    ahe = b("sess_afterhours_end", SESS_AFTERHOURS_END)
    n = _now_hhmm() if hm is None else hm
    if n < ao:
        return "pre"
    if n < ae:
        return "auction"
    if n < co:
        return "gap"
    if n < ame:
        return "am"
    if n < po:
        return "noon"
    if n < fs:
        return "pm"
    if n < ah:
        return "final"
    if n < ahe:
        return "afterhours"
    return "after"


def _tradeable_now(phase):
    """Phases in which a buy can be executed IMMEDIATELY via the normal price chase
    (continuous trading only, 09:30-11:30 + 13:00-15:00). After 15:00 there is no
    continuous trading -> closing signals route to the after-hours fixed-price session
    (STAR/ChiNext) or the next-day auction (main board), not an immediate chase."""
    return phase in ("am", "pm")


def _is_afterhours_board(code):
    """True if the code trades in the A-share after-hours fixed-price session (pan-hou
    ding-jia): STAR 688xxx.SH and ChiNext 300xxx.SZ only. Main board (60/00) has none."""
    c = (code or "").split(".")[0]
    return c.startswith("688") or c.startswith("30")   # STAR 688; ChiNext 300xxx/301xxx


def _state_path(name):
    """Absolute path for a small persistence file, alongside the active log (the
    sandbox-writable dir, typically bin.x64). Falls back to cwd."""
    base = None
    try:
        if _ACTIVE_LOG:
            base = os.path.dirname(_ACTIVE_LOG)
    except Exception:
        base = None
    if not base:
        try:
            base = os.getcwd()
        except Exception:
            base = "."
    return os.path.join(base, name)


_INSTANCE_ID = ""              # this interpreter instance's ownership token (set in init)
_INSTANCE_STALE = False        # latched True once a NEWER init is detected -> never orders again
_INSTANCE_CHK = [0.0]          # last instance-file check (epoch s), throttle container


def _instance_write():
    """Claim trading ownership for THIS instance: write a fresh unique id into the
    instance file. Called once from init(). The 226 root-cause fix: JunZhi can leave
    an OLD model instance running after a panel param toggle / chart reload (the
    2026-08-17 incident: a 14:23:44 instance with LIVE_TRADING=True kept running
    after the user unchecked the box, which re-inited a NEW instance with False --
    the zombie then legitimately passed its own three locks and submitted the 15:05
    after-hours buys). Newest init wins; every older instance goes read-only."""
    global _INSTANCE_ID
    _INSTANCE_ID = "%d-%d" % (int(time.time() * 1000), id(object()) % 1000000)
    try:
        with open(_state_path(INSTANCE_FILE), "w") as f:
            f.write(json.dumps({"id": _INSTANCE_ID, "ts": int(time.time() * 1000),
                                "live": bool(LIVE_TRADING)}))
        _log("instance token claimed", {"id": _INSTANCE_ID, "live": bool(LIVE_TRADING)})
    except Exception as e:
        _log("instance write ERROR", repr(e))


def _instance_stale():
    """True when a NEWER init() has claimed the instance file -> THIS instance is a
    zombie whose LIVE_TRADING/config snapshot may be outdated and must never place a
    real order. Latched once detected; re-read throttled to INSTANCE_CHECK_SEC; any
    read problem fails OPEN (not stale) so a broken file can't brick trading."""
    global _INSTANCE_STALE
    if BACKTEST or not _INSTANCE_ID:
        return False
    if _INSTANCE_STALE:
        return True
    now = time.time()
    if now - _INSTANCE_CHK[0] < INSTANCE_CHECK_SEC:
        return False
    _INSTANCE_CHK[0] = now
    try:
        with open(_state_path(INSTANCE_FILE), "r") as f:
            cur = (json.loads(f.read()) or {}).get("id", "")
    except Exception:
        return False
    if cur and cur != _INSTANCE_ID:
        _INSTANCE_STALE = True
        _log("STALE INSTANCE -> all orders disabled",
             {"mine": _INSTANCE_ID, "owner": cur})
        _flush_logs()
        return True
    return False


def _save_deferred(drv):
    """Persist the next-auction deferred-entry queue to disk so an overnight JunZhi
    restart does not drop post-close buy signals. Best-effort; never raises."""
    try:
        data = {"saved_day": time.strftime("%Y%m%d"),
                "entries": list(getattr(drv, "_deferred_entries", []) or [])}
        with open(_state_path(DEFERRED_STATE_FILE), "w") as f:
            json.dump(data, f)
    except Exception as e:
        _log("save_deferred ERROR", repr(e))


def _load_deferred(drv):
    """Reload the deferred-entry queue on init. Kept only if saved within the last
    few days (a stale weekend-old queue is discarded). Best-effort; never raises."""
    try:
        p = _state_path(DEFERRED_STATE_FILE)
        if not os.path.isfile(p):
            return
        with open(p, "r") as f:
            data = json.load(f) or {}
        ents = data.get("entries", []) or []
        sd = str(data.get("saved_day", "") or "")
        # discard if older than 4 calendar days (covers a Fri-close -> Mon-open gap)
        keep = False
        if sd and len(sd) == 8:
            try:
                saved = time.mktime(time.strptime(sd, "%Y%m%d"))
                keep = (time.time() - saved) <= 4 * 86400
            except Exception:
                keep = False
        if keep and isinstance(ents, list):
            drv._deferred_entries = ents
            _log("deferred queue reloaded", {"n": len(ents), "saved_day": sd})
        elif ents:
            _log("deferred queue discarded (stale)", {"n": len(ents), "saved_day": sd})
    except Exception as e:
        _log("load_deferred ERROR", repr(e))


# =====================================================================
# 13b. PLAN TASKS (220): pending buy/sell waiting on a price/structure condition
#   A 5-day-high buy is layered by FVG (see _tier_plan); the waiting tranche becomes a
#   PLAN polled here each tick. Plans persist to junzhi_plans.json and mirror to the
#   server /plans endpoint (WEB: positions -> plan tasks, grouped by account; user can add
#   a price-trigger plan / cancel / confirm). Kinds:
#     dfvg  buy : wait for a pullback to the daily-FVG mid (full position); cancel on a
#                 signal-day shooting star / a new high without pullback / broke stop.
#     hfvg  buy : 1/3 built now, wait 2/3 to the 1H-FVG mid.
#     ma50  buy : 1/2 built now, wait 1/2 near the 1H MA50.
#     manual_confirm buy : 52-week high + no FVG -> signal + order row only, awaits the
#                 WEB confirm command; never auto-executes.
#     price buy/sell : user price-trigger plan (trigger le/ge on target).
#     star_sell : display mirror of a takeover shooting-star deferred sell.
# =====================================================================
def _plan_to_dto(plan):
    """Server /plans payload (mirrors the plans table columns)."""
    return {"plan_id": plan.get("plan_id"), "symbol": plan.get("code"),
            "name": plan.get("name", ""), "side": plan.get("side"),
            "kind": plan.get("kind"), "qty": int(plan.get("qty", 0) or 0),
            "tier_now": float(plan.get("tier_now", 0.0) or 0.0),
            "target": plan.get("target"), "stop": plan.get("stop"),
            "trigger_dir": plan.get("trigger"), "fvg_source": plan.get("fvg_source", ""),
            "is_52w": 1 if plan.get("is_52w") else 0,
            "status": plan.get("status", "pending"),
            "source": plan.get("source", "auto"), "note": plan.get("note", ""),
            "created_at": int(plan.get("created_ts", 0) or 0),
            "updated_at": int(plan.get("updated_ts", 0) or 0)}


def _report_plan(drv, plan):
    """Mirror one plan's current state to the server (best-effort)."""
    if BACKTEST:
        return
    try:
        drv.comm.buffered_post("/plans", {"plans": [_plan_to_dto(plan)]})
    except Exception:
        pass


def _save_plans(drv):
    try:
        data = {"saved_day": time.strftime("%Y%m%d"),
                "plans": list((getattr(drv, "_plans", {}) or {}).values())}
        with open(_state_path(PLANS_STATE_FILE), "w") as f:
            json.dump(data, f)
    except Exception as e:
        _log("save_plans ERROR", repr(e))


def _load_plans(drv):
    """Reload active plans on init (drop filled/cancelled + anything older than 7 days).
    Best-effort; never raises."""
    if getattr(drv, "_plans_loaded", False):
        return
    drv._plans_loaded = True
    try:
        p = _state_path(PLANS_STATE_FILE)
        if not os.path.isfile(p):
            return
        with open(p, "r") as f:
            data = json.load(f) or {}
        for pl in (data.get("plans", []) or []):
            if not isinstance(pl, dict) or pl.get("status") in ("filled", "cancelled"):
                continue
            cd = str(pl.get("signal_day", "") or "")
            keep = True
            if cd and len(cd) == 8:
                try:
                    keep = (time.time() - time.mktime(time.strptime(cd, "%Y%m%d"))) <= 7 * 86400
                except Exception:
                    keep = True
            pid = pl.get("plan_id")
            if keep and pid:
                drv._plans[pid] = pl
        _log("plans reloaded", {"n": len(drv._plans)})
    except Exception as e:
        _log("load_plans ERROR", repr(e))


def _plan_sell_qty(code):
    """All sellable (can_use) volume for a code, floored to 100 lots. 0 if not held."""
    try:
        for p in (query_positions(_acct()) or []):
            if p.get("symbol") == code:
                return (int(p.get("can_use_volume", 0) or 0) // 100) * 100
    except Exception:
        pass
    return 0


def _has_active_plan(drv, code, side=None):
    """True if an active (pending/confirm_wait) plan already exists for this code (optionally
    matching side). Guards against duplicate plans as an entry signal persists across bars."""
    for pl in (getattr(drv, "_plans", {}) or {}).values():
        if pl.get("code") == code and pl.get("status") in ("pending", "confirm_wait"):
            if side is None or pl.get("side") == side:
                return True
    return False


def _add_plan(drv, plan):
    """Register a plan, assign id, persist + mirror to server, return its plan_id.
    Caller fills code/name/side/kind/qty and any of target/stop/trigger/... ."""
    try:
        drv._plan_seq = int(getattr(drv, "_plan_seq", 0)) + 1
        ts = int(time.time() * 1000)
        pid = plan.get("plan_id") or ("PL-%s-%d-%d" % (
            str(plan.get("code", "")).split(".")[0], ts, drv._plan_seq))
        plan["plan_id"] = pid
        plan.setdefault("status", "pending")
        plan.setdefault("source", "auto")
        plan.setdefault("signal_day", time.strftime("%Y%m%d"))
        plan.setdefault("created_ts", ts)
        plan["updated_ts"] = ts
        if not plan.get("name"):
            try:
                plan["name"] = stock_name(None, plan.get("code", ""))
            except Exception:
                plan["name"] = ""
        drv._plans[pid] = plan
        _save_plans(drv)
        _report_plan(drv, plan)
        _log("PLAN ADD %s" % plan.get("code", ""),
             {"id": pid, "kind": plan.get("kind"), "side": plan.get("side"),
              "qty": plan.get("qty"), "target": plan.get("target")})
        return pid
    except Exception as e:
        _log("add_plan ERROR", repr(e))
        return None


def _finish_plan(drv, plan, status, reason=""):
    """Terminal-state a plan (filled/cancelled): mirror + persist, drop from the active set."""
    try:
        plan["status"] = status
        plan["updated_ts"] = int(time.time() * 1000)
        if reason:
            plan["note"] = (str(plan.get("note", "")) + "|" + reason)[:250]
        _report_plan(drv, plan)
        drv._plans.pop(plan.get("plan_id"), None)
        _save_plans(drv)
        _log("PLAN %s %s" % (status.upper(), plan.get("code", "")),
             {"id": plan.get("plan_id"), "reason": reason})
    except Exception as e:
        _log("finish_plan ERROR", repr(e))


def _cancel_plan(drv, plan_id, reason="cancel"):
    pl = (getattr(drv, "_plans", {}) or {}).get(plan_id)
    if pl:
        _finish_plan(drv, pl, "cancelled", reason)
        return True
    return False


def _confirm_plan(drv, ctx, plan_id):
    """WEB confirm for a manual_confirm (52-week high, no FVG) plan -> execute the buy now."""
    pl = (getattr(drv, "_plans", {}) or {}).get(plan_id)
    if not pl or pl.get("kind") != "manual_confirm":
        return False
    if not (LIVE_TRADING and drv.cfg.running and drv.cfg.authorized):
        _log("plan confirm blocked (locks)", {"id": plan_id})
        return False
    code = pl.get("code"); qty = int(pl.get("qty", 0) or 0)
    if not code or qty <= 0:
        _finish_plan(drv, pl, "cancelled", "confirm_no_qty")
        return False
    try:
        px = _cur_price(ctx, code, pl.get("target") or 0)
        _start_chase(drv, ctx, "buy", code, qty, px, "plan_confirm")
        _finish_plan(drv, pl, "filled", "manual_confirm")
        return True
    except Exception as e:
        _log("plan confirm FAIL %s" % code, repr(e))
        return False


def _advance_plans(drv, ctx):
    """Per tick/timer: evaluate each active plan and execute or cancel. Poll-based (not a
    resting limit) so the new-high-without-pullback and signal-day shooting-star cancels
    are enforced. Gated by the three locks; buys/sells fire only in a continuous session.
    manual_confirm waits for the WEB confirm command; star_sell is a display mirror."""
    if BACKTEST or not getattr(drv, "_plans", None):
        return
    if not (LIVE_TRADING and drv.cfg.running and drv.cfg.authorized):
        return
    day = time.strftime("%Y%m%d")
    can_trade = _tradeable_now(_session_phase(drv.cfg))
    eps = float(drv.cfg.p("plan_new_high_eps", 0.03))   # runs 3%+ above signal high w/o pullback -> cancel
    max_days = int(drv.cfg.p("plan_max_days", 5))
    ratio = float(drv.cfg.p("shooting_star_ratio", SHOOTING_STAR_RATIO))
    star_win = (_now_hhmm() >= _hhmm(drv.cfg.p("shooting_star_time", SHOOTING_STAR_TIME),
                                     _hhmm(SHOOTING_STAR_TIME)))
    for pid in list(drv._plans):
        pl = drv._plans.get(pid)
        if not pl or pl.get("status") != "pending":
            continue
        kind = pl.get("kind"); code = pl.get("code"); side = pl.get("side")
        if kind in ("manual_confirm", "star_sell") or not code:
            continue                                        # not auto-executed here
        sd = str(pl.get("signal_day", "") or "")
        if sd and len(sd) == 8:                             # expiry
            try:
                if (time.time() - time.mktime(time.strptime(sd, "%Y%m%d"))) > max_days * 86400:
                    _finish_plan(drv, pl, "cancelled", "expired"); continue
            except Exception:
                pass
        cur = _cur_price(ctx, code, 0.0)
        if cur <= 0:
            continue
        target = pl.get("target"); stop = pl.get("stop"); trig = pl.get("trigger")
        # dfvg: a shooting-star on the SIGNAL DAY cancels the wait (needs 14:50 window).
        if kind == "dfvg" and pl.get("cancel_star") and sd == day and star_win:
            try:
                rec = md_ex(ctx, ["open", "high", "low", "close"], [code], PERIOD_D1, 2).get(code, {})
                if _is_shooting_star(rec, ratio)[0]:
                    _finish_plan(drv, pl, "cancelled", "signal_day_star"); continue
            except Exception:
                pass
        # buy waits: cancel if price makes a NEW HIGH without pulling back / breaks the stop.
        if side == "buy" and kind in ("dfvg", "hfvg", "ma50"):
            sh = pl.get("signal_high") or target
            if sh and cur >= float(sh) * (1.0 + eps):
                _finish_plan(drv, pl, "cancelled", "new_high_no_pullback"); continue
            if stop and cur <= float(stop):
                _finish_plan(drv, pl, "cancelled", "broke_stop"); continue
        # trigger check
        hit = False
        if kind in ("dfvg", "hfvg", "ma50"):                # buy on pullback to target
            hit = bool(target) and cur <= float(target)
        elif kind == "price":
            hit = bool(target) and (cur >= float(target) if trig == "ge" else cur <= float(target))
        if not hit or not can_trade:                        # not yet / not in a tradeable session
            continue
        qty = int(pl.get("qty", 0) or 0)
        try:
            if side == "sell":
                if qty <= 0:
                    qty = _plan_sell_qty(code)
                if qty > 0:
                    _start_chase(drv, ctx, "sell", code, qty, cur, "plan_%s" % kind)
                _finish_plan(drv, pl, "filled", "price_sell")
            elif qty > 0:
                _start_chase(drv, ctx, "buy", code, qty, cur, "plan_%s" % kind)
                _finish_plan(drv, pl, "filled", "pullback_buy")
            else:
                _finish_plan(drv, pl, "cancelled", "no_qty")
        except Exception as e:
            _log("advance_plans exec FAIL %s" % code, repr(e))
    _save_plans(drv)


# =====================================================================
# 14. STRATEGY ROUND OWNERSHIP
#   A code is "owned" (a strategy trade) from the first strategy BUY (order placed
#   or fill seen with remark 'XBY') until the broker position fully closes. While
#   owned, the position is system-managed -> auto stop-loss per pool/risk settings,
#   with NO manual "allow takeover" authorization needed. Persisted to disk so the
#   round survives restarts and is correct even when the bounded replay shows flat.
# =====================================================================
def _save_owned(drv):
    """Persist strategy-owned rounds to disk (best-effort; never raises)."""
    try:
        data = {"saved_day": time.strftime("%Y%m%d"),
                "owned": dict(getattr(drv, "_owned", {}) or {}),
                "round_seq": int(getattr(drv, "_round_seq", 0) or 0)}
        with open(_state_path(OWNED_STATE_FILE), "w") as f:
            json.dump(data, f)
    except Exception as e:
        _log("save_owned ERROR", repr(e))


def _load_owned(drv):
    """Reload owned rounds on init. Kept regardless of age (a round can span many
    days); only entries already closed for >30 days are pruned. Best-effort."""
    drv._owned_loaded = True
    try:
        p = _state_path(OWNED_STATE_FILE)
        if not os.path.isfile(p):
            return
        with open(p, "r") as f:
            data = json.load(f) or {}
        owned = data.get("owned", {}) or {}
        now = int(time.time() * 1000)
        clean = {}
        for code, st in owned.items():
            if not isinstance(st, dict):
                continue
            if st.get("closed") and (now - int(st.get("closed_ms", 0) or 0)) > 30 * 86400 * 1000:
                continue                                  # prune long-closed rounds
            clean[code] = st
        drv._owned = clean
        try:
            drv._round_seq = max(int(data.get("round_seq", 0) or 0),
                                 max([int(s.get("round_id", 0) or 0) for s in clean.values()] or [0]))
        except Exception:
            pass
        active = sum(1 for s in clean.values() if not s.get("closed"))
        _log("owned rounds reloaded", {"total": len(clean), "active": active})
    except Exception as e:
        _log("load_owned ERROR", repr(e))


def _mark_owned(drv, code, sysid="", note=""):
    """Mark `code` as a strategy trade (open a round if none is active). Records the
    broker order number (sysid) when known. Idempotent: a second buy in the same open
    round just appends the sysid. Called on every strategy BUY (order placed or fill
    seen with remark 'XBY'). Persists + returns the round dict."""
    if BACKTEST or not code:
        return None
    now = int(time.time() * 1000)
    st = drv._owned.get(code)
    if st is None or st.get("closed"):
        drv._round_seq = int(getattr(drv, "_round_seq", 0) or 0) + 1
        st = {"round_id": drv._round_seq, "opened_ms": now, "last_ms": now,
              "sysids": [], "closed": False, "closed_ms": 0}
        drv._owned[code] = st
        _log("round OPEN %s" % code, {"round": st["round_id"], "sysid": sysid, "note": note})
    st["last_ms"] = now
    sid = str(sysid or "").strip()
    if sid and sid not in st["sysids"]:
        st["sysids"].append(sid)
    _save_owned(drv)
    return st


def _is_owned(drv, code):
    """True if `code` is a strategy trade right now: either a local ACTIVE round
    (opened from this session's orders/fills) OR in the server-pushed owned set
    (strategy_rounds active = real strategy orders recorded / legacy backfill).
    The server set makes auto stop-loss apply to legacy strategy holdings even when
    the bounded replay shows flat and no order fired this session."""
    st = getattr(drv, "_owned", {}).get(code)
    if st and not st.get("closed"):
        return True
    try:
        return code in (drv.cfg.owned_symbols or [])
    except Exception:
        return False


def _reconcile_ownership(drv, deals, positions):
    """Per-cycle: (1) OPEN/continue rounds from today's strategy BUY fills (broker
    deals whose remark is 'XBY', offset=open / side=buy); (2) CLOSE rounds whose
    broker position has fully cleared (volume<=0 / absent) -> round over, ownership
    released (a later strategy buy starts a fresh round). Returns the list of codes
    whose round just closed (for a one-shot server report)."""
    if BACKTEST:
        return []
    now = int(time.time() * 1000)
    # (1) open/continue from strategy buy fills
    try:
        for o in deals or []:
            if not o or not o.get("strategy"):
                continue
            if o.get("side") != "buy":
                continue
            off = o.get("offset")
            if off is not None and int(off or 0) != 0:    # 0=open; skip explicit close legs
                continue
            _mark_owned(drv, o.get("symbol"), o.get("order_sysid", ""), "deal")
    except Exception as e:
        _log("reconcile(open) ERROR", repr(e))
    # (2) close rounds whose broker position is gone
    held = {}
    for p in positions or []:
        try:
            held[p.get("symbol")] = int(p.get("volume", 0) or 0)
        except Exception:
            held[p.get("symbol")] = 0
    closed = []
    try:
        for code, st in list(drv._owned.items()):
            if st.get("closed"):
                continue
            if held.get(code, 0) <= 0:
                st["closed"] = True
                st["closed_ms"] = now
                closed.append(code)
                _log("round CLOSE %s" % code, {"round": st.get("round_id"),
                     "sysids": st.get("sysids")})
    except Exception as e:
        _log("reconcile(close) ERROR", repr(e))
    if closed:
        _save_owned(drv)
    return closed


def _enqueue_deferred(drv, entry_signals, day=""):
    """Queue post-close (>=15:00) BUY signals for the NEXT day's call auction.
    Deduped by code; skips names already held. Captures the pool WEIGHT so a weight-9
    name can take the 09:15 limit-up fast path. A WEB 'deferred' informational row
    records WHY today produced no buy."""
    if BACKTEST or not entry_signals:
        return
    q = getattr(drv, "_deferred_entries", None)
    if q is None:
        q = []; drv._deferred_entries = q
    have = set(e.get("symbol") for e in q)
    try:
        held = set(p["symbol"] for p in (query_positions(_acct()) or [])
                   if p.get("volume", 0) > 0)
    except Exception:
        held = set()
    added = 0
    for s in entry_signals:
        code = s.get("symbol")
        if not code or code in have or code in held:
            continue
        pe = drv.cfg.pool_entry(code) or {}
        try:
            w = int(pe.get("weight", 5))
        except Exception:
            w = 5
        q.append({"symbol": code, "name": s.get("name", ""),
                  "entry": s.get("entry"), "sl": s.get("sl"),
                  "reason": s.get("reason", ""),
                  "confluence": bool(s.get("confluence")),
                  "weight": w,
                  "gen_day": day or time.strftime("%Y%m%d"),
                  "gen_ts": int(time.time() * 1000)})
        have.add(code); added += 1
        try:
            _report_failed_entry(drv, code, s.get("entry") or 0.0, 0, "DEFER",
                                 "deferred:next_auction", day)
        except Exception:
            pass
    if added:
        _save_deferred(drv)
        _log("entries deferred to next auction", {"added": added, "queue": len(q)})


def _enqueue_deferred_exit(drv, exit_signals, positions, day=""):
    """Queue post-close stop-loss SELLs that could not fill before 15:00 for the NEXT
    day's 09:15 GUARANTEED exit at the limit-down price. Only sells on positions still
    actually held; deduped by code."""
    if BACKTEST or not exit_signals:
        return
    held = set(p["symbol"] for p in (positions or []) if p.get("volume", 0) > 0)
    q = getattr(drv, "_deferred_exits", None)
    if q is None:
        q = []; drv._deferred_exits = q
    have = set(e.get("symbol") for e in q)
    added = 0
    for s in exit_signals or []:
        if s.get("side") != "sell":
            continue
        code = s.get("symbol")
        if not code or code in have or code not in held:
            continue
        q.append({"symbol": code, "name": s.get("name", ""),
                  "reason": s.get("reason", "stop"),
                  "gen_day": day or time.strftime("%Y%m%d")})
        have.add(code); added += 1
    if added:
        _save_deferred(drv)
        _log("stop-loss exits deferred to next 09:15", {"added": added, "queue": len(q)})


def _auction_buy_qty(drv, code, price, sl=None):
    """Risk-sized position for an auction buy AT `price` (max loss to `sl` bounded by
    the per-stock risk %, the user's '5%' value). Reuses the live sizing path."""
    try:
        acc = query_account(_acct())
    except Exception:
        acc = {}
    try:
        return _buy_qty(drv, code, price, sl, acc)
    except Exception:
        return 0


def _revalidate_entry(drv, ctx, code):
    """Re-run analyze_symbol for `code` and return its fresh entry dict (gates passed)
    or None. Drops signals that went stale overnight before an auction order fires."""
    try:
        fields = ["open", "high", "low", "close", "volume"]
        d1 = md_ex(ctx, fields, [code], PERIOD_D1, D1_BARS).get(code, {})
        h1 = md_ex(ctx, fields, [code], PERIOD_MAIN, MAIN_BARS).get(code, {})
        m15 = {}
        if bool(drv.cfg.p("m15_confirm_required", False)):
            m15 = md_ex(ctx, fields, [code], PERIOD_M15, M15_BARS).get(code, {})
        try:
            mkt = drv.market_status(ctx)
        except Exception:
            mkt = None
        res = drv.analyze_symbol(code, False, d1, h1, m15, mkt, 0.0)
        if res and res.get("entry") and res.get("gates_ok", True):
            return res["entry"]
    except Exception as e:
        _log("revalidate FAIL %s" % code, repr(e))
    return None


def _bull_fvg_top(ctx, drv, code, ref_price):
    """Top line of the most recent ACTIVE 60m bull FVG sitting BELOW ref_price (a
    pullback demand zone the price can retrace down into). Builds a throwaway
    ICTEngine over the 60m bars. Returns the top price or None."""
    try:
        rec = md_ex(ctx, ["open", "high", "low", "close"], [code],
                    PERIOD_MAIN, MAIN_BARS).get(code, {})
        bars = ohlc_bars(rec)
        times = rec.get("time", [])
        if len(bars) < 30:
            return None
        eng = ICTEngine()
        for i, (o, h, l, c) in enumerate(bars):
            t = _coerce_bartime(times[i]) if i < len(times) else i
            eng.warmup_bar(o, h, l, c, t)
        eng.finish_warmup()
        f = eng.recent_bull_fvg(ref_price)
        return float(f.top) if (f and f.top and f.top < ref_price) else None
    except Exception as e:
        _log("bull_fvg_top FAIL %s" % code, repr(e))
        return None


def _au_track(drv, code, name, side, kind, oid, qty, px, ref_px, note,
              sl=None, placed=True):
    """Register an auction order in drv._auction_orders for the 09:30 decision and
    return its WEB ref. kind in {stop, w9, priced, fvg}."""
    ref = "AU-%s-%s-%d" % (code.split(".")[0], kind, int(time.time() * 1000))
    drv._auction_orders[ref] = {"code": code, "name": name, "side": side,
                                "kind": kind, "order_id": oid, "qty": qty,
                                "px": px, "ref_px": ref_px, "note": note,
                                "sl": sl, "placed": placed}
    return ref


def _auction_open_batch(drv, ctx):
    """09:15 call-auction GUARANTEED-fill batch (no cancels in the auction):
      - deferred stop-loss SELLs -> sell limit at the LIMIT-DOWN price (fills bar a
        one-word limit-down board);
      - weight-9 BUYs -> buy limit at the LIMIT-UP price (risk-sized), so a high-
        conviction name is secured at the open.
    Both are placed once; the 09:30 resolver only reports their fill."""
    if BACKTEST or not (LIVE_TRADING and drv.cfg.running and drv.cfg.authorized):
        return
    accid = _acct()
    positions = query_positions(accid) or []
    posmap = {p["symbol"]: p for p in positions}
    w9_thr = int(drv.cfg.p("weight_limitup_threshold", 9))
    # ---- stop-loss SELLs @ limit-down ----
    exits = list(getattr(drv, "_deferred_exits", []) or [])
    keep_ex = []
    for e in exits:
        code = e.get("symbol")
        pos = posmap.get(code)
        can = int(pos.get("can_use_volume", 0)) if pos else 0
        if can < 100:
            continue                                       # nothing sellable -> drop
        pc = _prev_close_of(ctx, drv, code)
        _, dn = _limit_prices(code, pc)
        if dn <= 0:
            keep_ex.append(e); continue                    # no prev close yet -> retry
        qty = (can // 100) * 100
        note = "auction_stop@down:%s" % (e.get("reason") or "stop")
        oid, px, ok = _place_limit(ctx, accid, "sell", code, dn, qty, drv.cfg)
        ref = _au_track(drv, code, e.get("name", ""), "sell", "stop", oid, qty, px,
                        pc, note)
        _report_chase_order(drv, ref, code, "sell", px, qty,
                            "submitted" if ok else "rejected", note)
        _log("AUCTION STOP-SELL %s" % code, {"px": px, "qty": qty, "down": dn})
    drv._deferred_exits = keep_ex
    # ---- weight-9 BUYs @ limit-up ----
    revalid = bool(drv.cfg.p("auction_revalidate", AUCTION_REVALIDATE))
    q = list(getattr(drv, "_deferred_entries", []) or [])
    keep = []
    for e in q:
        code = e.get("symbol")
        if int(e.get("weight", 5)) < w9_thr:
            keep.append(e); continue                       # not a weight-9 -> 09:24 path
        if code in posmap:
            continue                                       # already held -> drop
        sl = e.get("sl")
        if revalid:
            sig = _revalidate_entry(drv, ctx, code)
            if not sig:
                _report_chase_order(drv, "AU-%s-stale" % code.split(".")[0], code,
                                    "buy", e.get("entry") or 0.0, 0, "rejected",
                                    "auction_stale")
                continue
            sl = sig.get("sl") or sl
        pc = _prev_close_of(ctx, drv, code)
        up, _ = _limit_prices(code, pc)
        if up <= 0:
            keep.append(e); continue
        qty = _auction_buy_qty(drv, code, up, sl)          # risk-sized at limit-up
        if qty <= 0:
            _report_chase_order(drv, "AU-%s-nocash" % code.split(".")[0], code,
                                "buy", up, 0, "rejected", "auction_no_cash")
            continue
        note = "auction_w9@up:%s" % (e.get("reason") or "entry")
        oid, px, ok = _place_limit(ctx, accid, "buy", code, up, qty, drv.cfg)
        ref = _au_track(drv, code, e.get("name", ""), "buy", "w9", oid, qty, px,
                        pc, note, sl)
        _report_chase_order(drv, ref, code, "buy", px, qty,
                            "submitted" if ok else "rejected", note, order_sysid=oid or "")
        _log("AUCTION W9-BUY %s" % code, {"px": px, "qty": qty, "up": up})
    drv._deferred_entries = keep
    _save_deferred(drv)


def _auction_price_batch(drv, ctx):
    """~09:24 priced BUY batch: by now the indicative auction price has formed. For
    each remaining (weight<9) deferred buy: re-validate, read the auction price, size
    by risk at THAT price. If the price is NOT too high (<= signal*(1+2%), or any
    confluence buy which bypasses the cap) -> rest a buy limit at the auction price.
    If too high BUT a 60m bull FVG exists below it -> arm an FVG-top pullback buy for
    the open. Otherwise abandon and wait for a new signal."""
    if BACKTEST or not (LIVE_TRADING and drv.cfg.running and drv.cfg.authorized):
        return
    accid = _acct()
    prem_cap = float(drv.cfg.p("auction_premium_pct", AUCTION_PREMIUM)) / 100.0
    try:
        held = set(p["symbol"] for p in (query_positions(accid) or [])
                   if p.get("volume", 0) > 0)
    except Exception:
        held = set()
    q = list(getattr(drv, "_deferred_entries", []) or [])
    keep = []
    for e in q:
        code = e.get("symbol")
        if code in held:
            continue
        entry_ref = float(e.get("entry") or 0.0)
        sl = e.get("sl")
        sig = _revalidate_entry(drv, ctx, code)
        if not sig:
            _report_chase_order(drv, "AU-%s-stale" % code.split(".")[0], code, "buy",
                                entry_ref, 0, "rejected", "auction_stale")
            continue
        entry_ref = float(sig.get("entry") or entry_ref)
        sl = sig.get("sl") or sl
        conf = bool(sig.get("confluence")) or bool(e.get("confluence"))
        aucpx = _cur_price(ctx, code, entry_ref)
        if aucpx <= 0:
            keep.append(e); continue                        # no price yet -> retry next tick
        too_high = (not conf) and entry_ref > 0 and aucpx > round(entry_ref * (1.0 + prem_cap), 2)
        if too_high:
            top = _bull_fvg_top(ctx, drv, code, aucpx)
            if top and top > 0:
                qty = _auction_buy_qty(drv, code, top, sl)
                if qty <= 0:
                    _report_chase_order(drv, "AU-%s-nocash" % code.split(".")[0],
                                        code, "buy", top, 0, "rejected", "auction_no_cash")
                    continue
                note = "auction_fvg@top:%s" % (e.get("reason") or "entry")
                _au_track(drv, code, e.get("name", ""), "buy", "fvg", None, qty,
                          round(top, 2), aucpx, note, sl, placed=False)
                _log("AUCTION FVG-ARM %s" % code, {"fvg_top": round(top, 2), "auc": aucpx})
            else:
                _report_chase_order(drv, "AU-%s-high" % code.split(".")[0], code,
                                    "buy", aucpx, 0, "rejected", "auction_too_high_no_fvg")
                _log("AUCTION TOO HIGH %s" % code, {"auc": aucpx, "entry": entry_ref})
            continue
        # acceptable price (or confluence bypass) -> rest a buy limit at the auction px
        px = round(aucpx, 2)
        qty = _auction_buy_qty(drv, code, px, sl)
        if qty <= 0:
            _report_chase_order(drv, "AU-%s-nocash" % code.split(".")[0], code, "buy",
                                px, 0, "rejected", "auction_no_cash")
            continue
        note = "auction%s:%s" % ("+conf" if conf else "", e.get("reason") or "entry")
        oid, px2, ok = _place_limit(ctx, accid, "buy", code, px, qty, drv.cfg)
        ref = _au_track(drv, code, e.get("name", ""), "buy", "priced", oid, qty, px2,
                        entry_ref, note, sl)
        _report_chase_order(drv, ref, code, "buy", px2, qty,
                            "submitted" if ok else "rejected", note)
        _log("AUCTION BUY %s" % code, {"px": px2, "qty": qty, "conf": conf})
    drv._deferred_entries = keep
    _save_deferred(drv)


def _resolve_auction_orders(drv, ctx):
    """09:30 continuous open: place any armed FVG-pullback limits, then settle every
    resting auction order. Filled -> record. A 'priced' buy still unfilled & valid &
    within the chase cap -> cancel + convert to a normal price chase, else give up.
    Guaranteed-fill 'w9'/'stop' orders unfilled (one-word board) are left resting.
    Just-placed 'fvg' limits are left for the pullback (abandoned later if unfilled)."""
    if BACKTEST or not getattr(drv, "_auction_orders", None):
        return
    if not (LIVE_TRADING and drv.cfg.running and drv.cfg.authorized):
        return
    accid = _acct()
    chase_cap = float(drv.cfg.p("chase_premium_pct", CHASE_PREMIUM * 100)) / 100.0
    for ref in list(drv._auction_orders):
        a = drv._auction_orders[ref]
        code = a["code"]; side = a["side"]; kind = a["kind"]
        # arm FVG pullback limit at the open (placed=False -> place now)
        if kind == "fvg" and not a.get("placed"):
            oid, px, ok = _place_limit(ctx, accid, "buy", code, a["px"], a["qty"], drv.cfg)
            a["order_id"] = oid; a["placed"] = True
            _report_chase_order(drv, ref, code, "buy", px, a["qty"],
                                "submitted" if ok else "rejected", a["note"])
            _log("AUCTION FVG-PLACE %s" % code, {"top": a["px"], "qty": a["qty"]})
            continue
        oid = a.get("order_id")
        st, traded, avgpx = _order_status(accid, oid)
        if st == _ORD_ST_FILLED or (traded > 0 and traded >= a["qty"]):
            _report_chase_order(drv, ref, code, side, a["px"], a["qty"], "filled",
                                a["note"], traded or a["qty"], avgpx or a["px"])
            _log("AUCTION FILLED %s %s" % (side, code), {"traded": traded})
            del drv._auction_orders[ref]; continue
        if kind in ("w9", "stop"):
            # guaranteed-fill order unfilled = a one-word limit board; leave it resting
            _log("AUCTION board-locked %s %s" % (side, code), {"px": a["px"]})
            del drv._auction_orders[ref]; continue
        if kind == "fvg":
            continue                                        # waiting for the pullback
        # 'priced' buy unfilled -> cancel + maybe convert to a continuous chase
        _cancel_order(ctx, accid, oid)
        st2, tr2, ax2 = _order_status(accid, oid)
        traded = max(traded, tr2); avgpx = ax2 or avgpx
        left = ((a["qty"] - traded) // 100) * 100
        if left < 100:
            _report_chase_order(drv, ref, code, "buy", a["px"], a["qty"], "filled",
                                a["note"], traded, avgpx or a["px"])
            del drv._auction_orders[ref]; continue
        sig = _revalidate_entry(drv, ctx, code)
        cur = _cur_price(ctx, code, a["ref_px"])
        if sig and cur > 0 and a["ref_px"] > 0 and cur <= round(a["ref_px"] * (1.0 + chase_cap), 2):
            _report_chase_order(drv, ref, code, "buy", a["px"], a["qty"], "rejected",
                                "auction_unfilled->chase", traded, avgpx)
            _start_chase(drv, ctx, "buy", code, left, cur, a["note"] + ">chase")
            _log("AUCTION->CHASE %s" % code, {"cur": cur, "left": left})
        else:
            _report_chase_order(drv, ref, code, "buy", a["px"], a["qty"], "rejected",
                                "auction_unfilled", traded, avgpx)
            _log("AUCTION GIVEUP %s" % code, {"cur": cur, "valid": bool(sig)})
        del drv._auction_orders[ref]


def _abandon_stale_fvg(drv, ctx):
    """Give up FVG-pullback buys that never filled by the watch cutoff (default the
    morning close). Filled -> record; else cancel + abandon."""
    if BACKTEST or not getattr(drv, "_auction_orders", None):
        return
    accid = _acct()
    for ref in list(drv._auction_orders):
        a = drv._auction_orders[ref]
        if a.get("kind") != "fvg" or not a.get("placed"):
            continue
        st, traded, avgpx = _order_status(accid, a.get("order_id"))
        if st == _ORD_ST_FILLED or (traded > 0 and traded >= a["qty"]):
            _report_chase_order(drv, ref, a["code"], "buy", a["px"], a["qty"], "filled",
                                a["note"], traded or a["qty"], avgpx or a["px"])
        else:
            _cancel_order(ctx, accid, a.get("order_id"))
            _report_chase_order(drv, ref, a["code"], "buy", a["px"], a["qty"],
                                "rejected", "auction_fvg_unfilled", traded, avgpx)
            _log("AUCTION FVG-GIVEUP %s" % a["code"], {"top": a["px"]})
        del drv._auction_orders[ref]


def _afterhours_tick(drv, ctx):
    """15:05-15:30 after-hours fixed-price session (STAR/ChiNext): submit the day's closing
    BUY/SELL signals (queued at the 15:00 final scan for 688/300) at the CLOSE price via
    passorder prType 49 (PRTP_AFTER_FIX). First-submitted-first-filled -> submit ASAP at
    15:05. Once/day (drv._afterhours_day). Gated by afterhours_enabled + the three trade
    locks. Sells first (free cash), then buys (risk-sized at the close price)."""
    if BACKTEST or drv is None:
        return
    if not bool(drv.cfg.p("afterhours_enabled", AFTERHOURS_ENABLED)):
        return
    if not (LIVE_TRADING and drv.cfg.running and drv.cfg.authorized):
        return
    if _instance_stale():
        return              # 226: zombie instance must never submit the 15:05 batch
    if _session_phase(drv.cfg) != "afterhours":
        return
    day = time.strftime("%Y%m%d")
    if getattr(drv, "_afterhours_day", None) == day:
        return
    drv._afterhours_day = day
    ents = list(getattr(drv, "_afterhours_entries", []) or [])
    exts = list(getattr(drv, "_afterhours_exits", []) or [])
    drv._afterhours_entries = []
    drv._afterhours_exits = []
    if not ents and not exts:
        return
    accid = _acct()
    pf = _g("passorder")
    if pf is None:
        _log("afterhours: passorder unavailable", {}); return
    try:
        positions = query_positions(accid)
    except Exception:
        positions = []
    posmap = {p["symbol"]: p for p in (positions or [])}
    held = set(posmap.keys())
    n = 0
    for s in exts:                                    # SELLS first (free up cash)
        code = s.get("symbol")
        pos = posmap.get(code)
        can = int(pos.get("can_use_volume", 0)) if pos else 0
        if not code or can <= 0:
            continue
        px = _cur_price(ctx, code, float(s.get("price") or 0.0))    # day close at 15:05
        qty = (can // 100) * 100
        if px <= 0 or qty <= 0:
            continue
        try:
            op = _optype(ctx, "sell", code, drv.cfg, False)
            pf(op, 1101, accid, code, PRTYPE_AFTER_FIX, round(px, 2), qty, "XBY", 1, ctx)
            _report_chase_order(drv, "AH-%s-sell-%s" % (code.split(".")[0], day),
                                code, "sell", round(px, 2), qty, "submitted", "afterhours")
            n += 1
            _log("AFTERHOURS SELL %s" % code, {"px": px, "qty": qty})
        except Exception as e:
            _log("afterhours sell FAIL %s" % code, repr(e))
    for s in ents:                                    # then BUYS (risk-sized at close)
        code = s.get("symbol")
        if not code or code in held:
            continue
        sig = _revalidate_entry(drv, ctx, code)       # re-confirm still a buy at the close
        if not sig:
            continue
        px = _cur_price(ctx, code, float(s.get("entry") or 0.0))
        qty = _auction_buy_qty(drv, code, px, sig.get("sl") or s.get("sl"))
        if px <= 0 or qty <= 0:
            continue
        try:
            op = _optype(ctx, "buy", code, drv.cfg, False)
            pf(op, 1101, accid, code, PRTYPE_AFTER_FIX, round(px, 2), qty, "XBY", 1, ctx)
            _report_chase_order(drv, "AH-%s-buy-%s" % (code.split(".")[0], day),
                                code, "buy", round(px, 2), qty, "submitted", "afterhours")
            n += 1
            _log("AFTERHOURS BUY %s" % code, {"px": px, "qty": qty})
        except Exception as e:
            _log("afterhours buy FAIL %s" % code, repr(e))
    _log("afterhours done", {"submitted": n, "day": day})
    _flush_logs()


def _premarket_tick(drv, ctx):
    """Phase-driven pre-market driver, called from BOTH handlebar and the timer
    (whichever fires). Idempotent per day via the *_day guards:
      09:15 -> _auction_open_batch (stop-sell @ down + weight-9 buy @ up)
      09:24 -> _auction_price_batch (priced buys / FVG arms)
      09:30 -> _resolve_auction_orders (place FVG limits + settle)
      >= fvg_watch_until -> _abandon_stale_fvg."""
    if BACKTEST or drv is None:
        return
    if not bool(drv.cfg.p("premarket_enabled", PREMARKET_ENABLED)):
        return
    if not (LIVE_TRADING and drv.cfg.running and drv.cfg.authorized):
        return
    phase = _session_phase(drv.cfg)
    day = time.strftime("%Y%m%d")
    now = _now_hhmm()
    price_hm = _hhmm(drv.cfg.p("sess_auction_price", "09:24"), 924)
    fvg_until = _hhmm(drv.cfg.p("fvg_watch_until", SESS_AM_END), _hhmm(SESS_AM_END))
    try:
        if phase == "auction":
            if drv._auction_open_day != day:
                drv._auction_open_day = day
                _auction_open_batch(drv, ctx)
            if now >= price_hm and drv._auction_price_day != day:
                drv._auction_price_day = day
                _auction_price_batch(drv, ctx)
        elif phase in ("gap", "am", "noon", "pm"):
            if drv._auction_decide_day != day and drv._auction_orders:
                drv._auction_decide_day = day
                _resolve_auction_orders(drv, ctx)
            if now >= fvg_until:
                _abandon_stale_fvg(drv, ctx)
    except Exception as e:
        _log("premarket_tick ERROR", repr(e))


# (module-level "MODULE LOADED" breadcrumb removed: no bare calls at import time,
#  so QMT's live formula loader proceeds to call init(). init() now logs
#  "INIT ENTERED" as the first breadcrumb.)
