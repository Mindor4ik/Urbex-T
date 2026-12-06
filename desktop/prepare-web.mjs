import fs from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';

const __filename = fileURLToPath(import.meta.url);
const __dirname = path.dirname(__filename);

const rootDist = path.resolve(__dirname, '..', 'dist');
const desktopWebDist = path.resolve(__dirname, 'web-dist');

if (!fs.existsSync(path.join(rootDist, 'index.html'))) {
  console.error(`Expected Vite build output at ${rootDist}. Run "npm run build" in repo root first.`);
  process.exit(1);
}

fs.rmSync(desktopWebDist, { recursive: true, force: true });
fs.cpSync(rootDist, desktopWebDist, { recursive: true, force: true });

// Remove workspace chat screenshot attachments if present in public/assets/aistudio
const aiStudioAssets = path.join(desktopWebDist, 'assets', 'aistudio');
if (fs.existsSync(aiStudioAssets)) {
  fs.rmSync(aiStudioAssets, { recursive: true, force: true });
}

console.log(`Prepared desktop web bundle at ${desktopWebDist}`);
