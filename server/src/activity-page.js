// Milkers Stats (the Discord Activity): the page and its script.
// The script is built from server/activity by the deploy (esbuild) into activity-app.gen.js; the copy in the repo is a stand-in.
import app from "./activity-app.gen.js";

const PAGE = `<!doctype html>
<html lang="en"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1">
<title>Milkers Stats</title>
<style>
:root{--bg:#fbf5ee;--card:#fffdf9;--ink:#3b2a2c;--soft:#8a7072;--line:#eddccf;--rose:#c2577a;--rose2:#f6dbe3;--cream:#f4e6d4;--ok:#5f8f5a}
*{box-sizing:border-box}html,body{margin:0;background:var(--bg);color:var(--ink);font:14px/1.45 "Segoe UI",system-ui,sans-serif}
#app{max-width:1100px;margin:0 auto;padding:18px 18px 40px}
header{display:flex;align-items:center;gap:12px;margin-bottom:16px}
header h1{font:700 22px/1 Georgia,serif;margin:0;color:var(--rose)}header .sub{color:var(--soft);font-size:12px}
.back{border:1px solid var(--line);background:var(--card);border-radius:8px;padding:6px 10px;cursor:pointer;color:var(--ink)}
.search{flex:1;display:flex}.search input{flex:1;border:1px solid var(--line);background:var(--card);border-radius:20px;padding:9px 16px;font:inherit;color:var(--ink);outline:none}
.search input:focus{border-color:var(--rose)}
.grid{display:grid;grid-template-columns:repeat(auto-fit,minmax(300px,1fr));gap:14px}
.card{background:var(--card);border:1px solid var(--line);border-radius:14px;padding:14px 16px}
.card h2{font:700 15px Georgia,serif;margin:0 0 10px;color:var(--rose)}
.row{display:flex;align-items:center;gap:10px;padding:6px 4px;border-radius:8px}.row.link{cursor:pointer}.row.link:hover{background:var(--rose2)}
.rank{width:22px;text-align:right;color:var(--soft);font-weight:700}.grow{flex:1;min-width:0}.name{font-weight:600}.muted{color:var(--soft);font-size:12px}
.num{font-weight:700;white-space:nowrap}.pill{display:inline-block;background:var(--cream);border-radius:10px;padding:1px 8px;font-size:11px;margin-right:4px}
.pill.on{background:#dcebd6;color:var(--ok)}.bar{height:6px;background:var(--cream);border-radius:3px;overflow:hidden;margin-top:4px}.bar i{display:block;height:100%;background:var(--rose)}
.hero{display:flex;flex-wrap:wrap;gap:12px;align-items:flex-end;margin-bottom:14px}.hero h2{font:700 26px Georgia,serif;margin:0}
.tiles{display:grid;grid-template-columns:repeat(auto-fit,minmax(130px,1fr));gap:10px;margin-bottom:14px}
.tile{background:var(--card);border:1px solid var(--line);border-radius:12px;padding:10px 12px}.tile b{display:block;font-size:20px}.tile span{color:var(--soft);font-size:12px}
table{width:100%;border-collapse:collapse}th{text-align:left;color:var(--soft);font-weight:600;font-size:12px;padding:4px 6px;border-bottom:1px solid var(--line)}
td{padding:6px;border-bottom:1px solid var(--line)}tr.link{cursor:pointer}tr.link:hover td{background:var(--rose2)}
.msg{text-align:center;color:var(--soft);padding:60px 10px}.empty{color:var(--soft);padding:6px 4px}
</style></head><body><div id="app"><div class="msg">Opening Milkers Stats…</div></div>
<script src="app.js"></script></body></html>`;

export function html() {
  return new Response(PAGE, { headers: { "content-type": "text/html; charset=utf-8", "cache-control": "no-store" } });
}
export function script() {
  return new Response(app, { headers: { "content-type": "text/javascript; charset=utf-8", "cache-control": "no-store" } });
}
