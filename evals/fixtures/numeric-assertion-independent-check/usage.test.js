const assert = require("node:assert/strict");
const { cacheReadPercent } = require("./usage");
assert.equal(cacheReadPercent(800, 910), 90);
