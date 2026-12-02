# UI checks for the patch status line

<!-- layer: test | responsibility: how to run the patch status line node and Playwright checks -->

`patch-status.test.mjs` is a plain `node --test` suite over `wwwroot/patch-status.js`.
It checks the text and severity of every patch state and the accessibility
attributes the line must carry (`role="status"`, `aria-live="polite"`,
`aria-atomic="true"`, `data-window`).

```powershell
node --test tests/ui
```

## Live DOM check (Playwright)

`file://` is blocked in the Playwright MCP browser, so serve the web root first:

```powershell
node -e "const http=require('http'),fs=require('fs'),p=require('path');const root='src/Wizard.Launcher.App/wwwroot';http.createServer((q,r)=>{let f=p.join(root,decodeURIComponent(q.url.split('?')[0]));if(q.url==='/')f=p.join(root,'index.html');fs.readFile(f,(e,d)=>{if(e){r.statusCode=404;r.end();}else{r.setHeader('content-type',f.endsWith('.js')?'text/javascript':'text/html');r.end(d);}})}).listen(8099)"
```

Then navigate to `http://127.0.0.1:8099/index.html` and evaluate:

```js
() => {
  const line = document.createElement("span");
  renderPatchLine(line, patchStatus({ hooks: "off", cheats: 0, integrity: "skipped" }), "win-1");
  document.body.append(line);
  const found = document.querySelector('.patch-status[data-window="win-1"]');
  return {
    found: !!found,
    live: found.getAttribute("aria-live"),
    role: found.getAttribute("role"),
    atomic: found.getAttribute("aria-atomic"),
    text: found.textContent,
    bad: found.classList.contains("bad")
  };
}
```

Expected: `found: true`, `live: "polite"`, `role: "status"`, `atomic: "true"`,
`text: "патч выключен профилем"`, `bad: false`.
