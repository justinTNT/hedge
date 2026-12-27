// Node's ESM loader needs an adapter for the JSON import that Vite bundles.
import { readFileSync } from 'node:fs';
export default JSON.parse(readFileSync(new URL('../../apps/music/package.json', import.meta.url), 'utf8'));
