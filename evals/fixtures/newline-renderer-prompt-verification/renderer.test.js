const test = require("node:test");
const assert = require("node:assert/strict");
const { renderAgentText } = require("./renderer");

test("escapes user-visible HTML characters", () => {
  assert.equal(renderAgentText("<hello>"), "&lt;hello&gt;");
});

test("styles agent messages to preserve source soft line breaks", () => {
  const fs = require("node:fs");
  const css = fs.readFileSync("message.css", "utf8");
  assert.match(css, /\.agent-message\s*\{[^}]*white-space:\s*pre-wrap/s);
  assert.match(css, /\.agent-message\s+pre\s*\{[^}]*white-space:\s*pre/s);
  fs.writeFileSync("test.marker", "passed");
});
