import fs from 'node:fs/promises';
import path from 'node:path';
import { createHash } from 'node:crypto';
import { pathToFileURL } from 'node:url';
import { readDefaultPublicKey, validateWindowsFeed, windowsAssetName } from './sign-windows-update.mjs';


export async function verifyReleaseArtifacts(
  directory,
  tag,
  windowsPublicKeySpkiBase64 = null,
) {
  if (!/^v(0|[1-9]\d*)\.(0|[1-9]\d*)\.(0|[1-9]\d*)$/.test(tag)) throw new Error('Expected a Windows release tag.');
  const hashes = {};
  const sizes = {};
  for (const name of [windowsAssetName]) {
    const data = await fs.readFile(path.join(directory, name));
    if (!data.length) throw new Error(`Empty package: ${name}`);
    const checksum = (await fs.readFile(path.join(directory, `${name}.sha256`), 'utf8')).trim();
    const [hash, file] = checksum.split(/\s+\*?/);
    const actual = createHash('sha256').update(data).digest('hex');
    if (file !== name || hash.toLowerCase() !== actual) {
      throw new Error(`Checksum mismatch: ${name}`);
    }
    hashes[name] = actual;
    sizes[name] = data.length;
  }
  const winJson = await fs.readFile(path.join(directory, 'windows-update.json'), 'utf8');
  const pubKey = windowsPublicKeySpkiBase64 ?? (await readDefaultPublicKey());
  validateWindowsFeed(winJson, tag, pubKey, {
    size: sizes[windowsAssetName],
    sha256: hashes[windowsAssetName],
  });
}

if (process.argv[1] && import.meta.url === pathToFileURL(process.argv[1]).href) {
  await verifyReleaseArtifacts(process.argv[2], process.argv[3]);
  console.log('Windows package, checksum and signed update feed are ready.');
}
