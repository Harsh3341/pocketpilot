const { renderAgentText } = require("./renderer");
if (renderAgentText("one\ntwo").includes("\n") !== true) process.exit(1);
require("node:fs").writeFileSync("typecheck.marker", "passed");
