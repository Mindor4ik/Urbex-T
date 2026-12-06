import assert from 'node:assert/strict';
import fs from 'node:fs';
import path from 'node:path';
import test from 'node:test';
import { createRequire } from 'node:module';
import { fileURLToPath } from 'node:url';

const require = createRequire(import.meta.url);
const __dirname = path.dirname(fileURLToPath(import.meta.url));
const { resolveAppRequestFile, isSafeExternalUrl } = require('./resolveRequestPath.cjs');

const WEB_ROOT = '/virtual/web-dist';
const KNOWN_FILES = new Set([
  path.resolve(WEB_ROOT, 'index.html'),
  path.resolve(WEB_ROOT, 'favicon.svg'),
  path.resolve(WEB_ROOT, 'assets', 'app.js'),
]);

const mockExists = (p) => KNOWN_FILES.has(path.resolve(p));
const mockStat = () => ({ isFile: () => true });

test('resolveAppRequestFile: serves index.html for root and unknown SPA paths', () => {
  const indexHtml = path.resolve(WEB_ROOT, 'index.html');
  assert.equal(
    resolveAppRequestFile('app://urbex-t/', WEB_ROOT, mockExists, mockStat),
    indexHtml,
  );
  assert.equal(
    resolveAppRequestFile('app://urbex-t/map/sector-7?mode=pda', WEB_ROOT, mockExists, mockStat),
    indexHtml,
  );
});

test('resolveAppRequestFile: resolves existing static assets safely', () => {
  assert.equal(
    resolveAppRequestFile('app://urbex-t/assets/app.js?v=123', WEB_ROOT, mockExists, mockStat),
    path.resolve(WEB_ROOT, 'assets', 'app.js'),
  );
  assert.equal(
    resolveAppRequestFile('app://urbex-t/favicon.svg', WEB_ROOT, mockExists, mockStat),
    path.resolve(WEB_ROOT, 'favicon.svg'),
  );
});

test('resolveAppRequestFile: blocks directory traversal and non-app schemes', () => {
  const indexHtml = path.resolve(WEB_ROOT, 'index.html');
  assert.equal(
    resolveAppRequestFile('app://urbex-t/../../etc/passwd', WEB_ROOT, mockExists, mockStat),
    indexHtml,
  );
  assert.equal(
    resolveAppRequestFile('app://urbex-t/%2e%2e/%2e%2e/secret.txt', WEB_ROOT, mockExists, mockStat),
    indexHtml,
  );
  assert.equal(
    resolveAppRequestFile('file:///C:/Windows/System32/cmd.exe', WEB_ROOT, mockExists, mockStat),
    indexHtml,
  );
});

test('isSafeExternalUrl: allows only http and https URLs', () => {
  assert.equal(isSafeExternalUrl('https://github.com/Mindor4ik/Urbex-T'), true);
  assert.equal(isSafeExternalUrl('http://127.0.0.1:8080'), true);
  assert.equal(isSafeExternalUrl('javascript:alert(1)'), false);
  assert.equal(isSafeExternalUrl('file:///C:/test.exe'), false);
  assert.equal(isSafeExternalUrl(''), false);
});

test('desktop icon assets exist and contain valid PNG and multi-size ICO headers', () => {
  const pngPath = path.join(__dirname, 'assets', 'icon.png');
  const icoPath = path.join(__dirname, 'assets', 'icon.ico');
  const png = fs.readFileSync(pngPath);
  const ico = fs.readFileSync(icoPath);

  // PNG magic header
  assert.deepEqual([...png.subarray(0, 8)], [137, 80, 78, 71, 13, 10, 26, 10]);
  // ICO magic header: reserved=0, type=1, count>=7 (last entry 256x256 stored as width=0)
  assert.equal(ico.readUInt16LE(0), 0);
  assert.equal(ico.readUInt16LE(2), 1);
  const count = ico.readUInt16LE(4);
  assert.ok(count >= 7);
  const lastEntryOffset = 6 + (count - 1) * 16;
  assert.equal(ico.readUInt8(lastEntryOffset), 0); // 256px width
  assert.equal(ico.readUInt8(lastEntryOffset + 1), 0); // 256px height
});
