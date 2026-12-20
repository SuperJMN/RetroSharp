import { defineConfig } from '@vscode/test-cli';
import * as path from 'node:path';

// The tests' own xdg-open records what it was asked to open, so no test starts a real application.
const fakeBin = path.resolve('test/fixtures/bin');

export default defineConfig({
    files: 'out/test/integration/**/*.test.js',
    workspaceFolder: 'test/fixtures/workspace',
    launchArgs: ['--disable-extensions'],
    env: { PATH: `${fakeBin}${path.delimiter}${process.env.PATH}` },
    mocha: {
        ui: 'tdd',
        timeout: 120000,
    },
});
