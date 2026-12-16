import assert from 'node:assert/strict';
import test from 'node:test';
import { fetchPublishedReleases, compareSemverTags, prepareFeeds } from '../prepare-feeds.mjs';

test('release lookup follows pagination and fails on an incomplete lookup', async () => {
  const pages = [];
  const result = await fetchPublishedReleases(async url => {
    const page = Number(new URL(url).searchParams.get('page'));
    pages.push(page);
    return { ok: true, json: async () => page === 1 ? Array.from({ length: 100 }, (_, id) => ({ id })) : [{ id: 100 }] };
  });
  assert.deepEqual(pages, [1, 2]);
  assert.equal(result.length, 101);
  await assert.rejects(fetchPublishedReleases(async () => ({ ok: false, status: 503 })), /503/);
});

test('semantic versions sort numerically and an empty inventory has no Windows feed', async () => {
  assert.ok(compareSemverTags('v1.10.0', 'v1.9.9') < 0);
  assert.ok(compareSemverTags('v2.0.0', 'v1.99.99') < 0);
  assert.equal(compareSemverTags('v1.2.3', 'v1.2.3'), 0);
  const result = await prepareFeeds({ fetcher: async () => ({ ok: true, json: async () => [] }) });
  assert.deepEqual(result, { windows: null });
});
