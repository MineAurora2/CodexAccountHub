import assert from 'node:assert/strict';
import test from 'node:test';
import fs from 'node:fs';
import os from 'node:os';
import path from 'node:path';
import { validateReleaseTag } from '../validate-release-tag.mjs';

test('release tag must match both Windows version sources', () => {
  const version = fs.readFileSync('Sources/SwitcherCore/Models.swift', 'utf8')
    .match(/public static let current = "([^"]+)"/)[1];
  assert.equal(validateReleaseTag(`v${version}`), version);
  for (const tag of [`windows-v${version}`, 'v01.1.0', 'v0.1', 'v0.1.0-rc1', 'v999.0.0']) {
    assert.throws(() => validateReleaseTag(tag));
  }
  const root = fs.mkdtempSync(path.join(os.tmpdir(), 'switcher-version-'));
  try {
    for (const file of ['Sources/SwitcherCore/Models.swift', 'windows/Directory.Build.props']) {
      fs.mkdirSync(path.dirname(path.join(root, file)), { recursive: true });
      fs.copyFileSync(file, path.join(root, file));
    }
    const props = path.join(root, 'windows/Directory.Build.props');
    fs.writeFileSync(props, fs.readFileSync(props, 'utf8').replace(`<Version>${version}</Version>`, '<Version>999.0.0</Version>'));
    assert.throws(() => validateReleaseTag(`v${version}`, root), /Windows version sources/);
  } finally { fs.rmSync(root, { recursive: true }); }
});

test('publication waits for Windows build and verifies artifacts before publishing', () => {
  const release = fs.readFileSync('.github/workflows/release.yml', 'utf8');
  const windows = fs.readFileSync('.github/workflows/windows.yml', 'utf8');
  assert.match(release, /tags:\s*\n\s*- "v\*"/);
  assert.match(release, /needs: \[validate, windows\]/);
  assert.match(release, /verify-release-artifacts\.mjs/);
  assert.match(release, /--draft --verify-tag/);
  assert.match(release, /--draft=false --latest/);
  assert.match(windows, /workflow_call:/);
  assert.doesNotMatch(windows, /gh release create|tags:/);
  assert.match(windows, /-- proxy/);
});
