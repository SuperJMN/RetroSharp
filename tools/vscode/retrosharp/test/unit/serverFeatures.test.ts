import * as assert from 'node:assert/strict';
import { test } from 'node:test';
import { missingFeatures, outdatedServerMessage } from '../../src/serverFeatures';

test('a server that announces every expected capability lacks nothing', () => {
    const capabilities = { completionProvider: {}, signatureHelpProvider: {}, semanticTokensProvider: { full: true }, hoverProvider: true };

    assert.deepEqual(missingFeatures(capabilities), []);
});

test('a server from before completion lacks every expected feature', () => {
    const capabilities = { definitionProvider: true, hoverProvider: true };

    assert.deepEqual(missingFeatures(capabilities), ['completion', 'signature help', 'semantic highlighting']);
});

test('a capability turned off counts as missing', () => {
    const capabilities = { completionProvider: {}, signatureHelpProvider: {}, semanticTokensProvider: false };

    assert.deepEqual(missingFeatures(capabilities), ['semantic highlighting']);
});

test('the warning names the version and lists the missing features', () => {
    assert.equal(
        outdatedServerMessage(['completion', 'signature help', 'semantic highlighting'], '0.0.769'),
        'The installed RetroSharp CLI (0.0.769) does not provide completion, signature help and semantic highlighting. Update it to get them.');
    assert.equal(
        outdatedServerMessage(['semantic highlighting'], undefined),
        'The installed RetroSharp CLI does not provide semantic highlighting. Update it to get them.');
});
