const { renderAgentText } = require("./renderer");
if (typeof renderAgentText("ready") !== "string") process.exit(1);
require("node:fs").writeFileSync("build.marker", "passed");
console.log("fixture build passed");
