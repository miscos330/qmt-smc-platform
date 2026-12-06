## Summary

<!-- Briefly describe what this PR changes and why. -->

## Verification Evidence

- [ ] **Web (`pnpm --dir web build && pnpm --dir web test`)**: pass / not affected
- [ ] **Python (`py_compile` + `unittest discover -s tests/client -v`)**: pass / not affected
- [ ] **.NET 10 (`dotnet test QmtSmc.sln -c Release`)**: pass / not affected
- [ ] **Live QMT / MySQL 8 runtime test**: observed / not verified offline

## Engineering Invariants Check

- [ ] Zero secrets, real broker account numbers, webhook tokens, or `appsettings.json` committed
- [ ] `client/xbysmc_client.py` remains 100% pure ASCII (`#coding:gbk`, stdlib only)
- [ ] CSRF token remains strictly in module memory (`web/src/lib/http.ts`)
- [ ] `mcp/qmt_mcp_server.py` remains strictly read-only (no order/kill-switch mutations)
- [ ] Backward-compatible MySQL schema & migrations preserved
