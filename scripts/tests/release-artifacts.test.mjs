import assert from 'node:assert/strict';
import crypto from 'node:crypto';
import test from 'node:test';
import fs from 'node:fs/promises';
import os from 'node:os';
import path from 'node:path';
import { verifyReleaseArtifacts } from '../verify-release-artifacts.mjs';
import { signWindowsUpdate, windowsAssetName } from '../sign-windows-update.mjs';

test('publishing requires an intact Windows package and matching signed feed', async () => {
  const dir = await fs.mkdtemp(path.join(os.tmpdir(), 'switcher-assets-'));
  const { privateKey, publicKey } = crypto.generateKeyPairSync('ec', { namedCurve: 'prime256v1' });
  const privPem = privateKey.export({ type: 'pkcs8', format: 'pem' });
  const pubSpki = publicKey.export({ type: 'spki', format: 'der' }).toString('base64');
  const payload = Buffer.from('synthetic-windows-exe');
  try {
    await fs.writeFile(path.join(dir, windowsAssetName), payload);
    await fs.writeFile(path.join(dir, windowsAssetName + '.sha256'), crypto.createHash('sha256').update(payload).digest('hex') + '  ' + windowsAssetName + '\n');
    await signWindowsUpdate(dir, 'v1.2.3', privPem, pubSpki);
    await verifyReleaseArtifacts(dir, 'v1.2.3', pubSpki);
    await assert.rejects(verifyReleaseArtifacts(dir, 'v1.2.4', pubSpki));
    const feedPath = path.join(dir, 'windows-update.json');
    const manifest = JSON.parse(await fs.readFile(feedPath, 'utf8'));
    manifest.size += 1;
    await fs.writeFile(feedPath, JSON.stringify(manifest));
    await assert.rejects(verifyReleaseArtifacts(dir, 'v1.2.3', pubSpki));
    await signWindowsUpdate(dir, 'v1.2.3', privPem, pubSpki);
    await fs.writeFile(path.join(dir, windowsAssetName), 'corrupt');
    await assert.rejects(verifyReleaseArtifacts(dir, 'v1.2.3', pubSpki), /Checksum mismatch/);
    await fs.unlink(path.join(dir, windowsAssetName));
    await assert.rejects(verifyReleaseArtifacts(dir, 'v1.2.3', pubSpki), /ENOENT/);
  } finally { await fs.rm(dir, { recursive: true }); }
});
