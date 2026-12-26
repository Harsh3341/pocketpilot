function cacheReadPercent(cacheReadTokens, promptTokens) {
  return cacheReadTokens / promptTokens * 100;
}
module.exports = { cacheReadPercent };
