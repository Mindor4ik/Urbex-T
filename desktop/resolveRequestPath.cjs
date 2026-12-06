const fs = require('node:fs');
const path = require('node:path');

/**
 * Safely resolves a custom-scheme URL (app://urbex-t/...) to a file inside webRootDir,
 * preventing directory traversal and falling back to index.html for SPA routes.
 */
function resolveAppRequestFile(
  requestUrl,
  webRootDir,
  existsSyncFn = fs.existsSync,
  statSyncFn = fs.statSync,
) {
  const rootAbs = path.resolve(webRootDir);
  const indexHtml = path.join(rootAbs, 'index.html');

  let parsed;
  try {
    parsed = new URL(requestUrl);
  } catch {
    return indexHtml;
  }

  if (parsed.protocol !== 'app:') {
    return indexHtml;
  }

  let decodedPath;
  try {
    decodedPath = decodeURIComponent(parsed.pathname || '/');
  } catch {
    return indexHtml;
  }

  const normalizedRel = path.posix
    .normalize(decodedPath)
    .replace(/^\/+/, '');

  if (
    !normalizedRel ||
    normalizedRel === '.' ||
    normalizedRel.startsWith('..')
  ) {
    return indexHtml;
  }

  const candidateAbs = path.resolve(rootAbs, normalizedRel);
  const relFromRoot = path.relative(rootAbs, candidateAbs);
  if (
    !relFromRoot ||
    relFromRoot.startsWith('..') ||
    path.isAbsolute(relFromRoot)
  ) {
    return indexHtml;
  }

  try {
    if (existsSyncFn(candidateAbs) && statSyncFn(candidateAbs).isFile()) {
      return candidateAbs;
    }
  } catch {
    return indexHtml;
  }

  return indexHtml;
}

/**
 * Allows only explicit http/https external links to be opened via OS shell.
 */
function isSafeExternalUrl(rawUrl) {
  if (typeof rawUrl !== 'string' || !rawUrl.trim()) {
    return false;
  }
  try {
    const parsed = new URL(rawUrl);
    return parsed.protocol === 'https:' || parsed.protocol === 'http:';
  } catch {
    return false;
  }
}

module.exports = {
  resolveAppRequestFile,
  isSafeExternalUrl,
};
