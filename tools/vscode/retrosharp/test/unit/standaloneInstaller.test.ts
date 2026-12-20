import * as assert from 'node:assert/strict';
import * as cp from 'node:child_process';
import * as fs from 'node:fs';
import * as http from 'node:http';
import { AddressInfo } from 'node:net';
import * as os from 'node:os';
import * as path from 'node:path';
import { test } from 'node:test';
import { standaloneAsset } from '../../src/cliInstall';
import { fetchRelease, installedStandaloneVersions, installStandalone } from '../../src/standaloneInstaller';

// An AppImage stand-in: extracting it writes a CLI that prints its version, as the real one unpacks squashfs-root.
const fakeAppImage = `#!/bin/sh
if [ "$1" = "--appimage-extract" ]; then
  mkdir -p squashfs-root/usr/bin
  printf '#!/bin/sh\\necho 9.9.9\\n' > squashfs-root/usr/bin/retrosharp
  chmod +x squashfs-root/usr/bin/retrosharp
fi
`;

test('a release found through the API installs as an extracted CLI that runs', { skip: process.platform !== 'linux' }, async () => {
    const server = http.createServer((request, response) => {
        const base = `http://127.0.0.1:${(server.address() as AddressInfo).port}`;
        if (request.url === '/releases/latest') {
            response.setHeader('Content-Type', 'application/json');
            response.end(JSON.stringify({
                tag_name: 'v9.9.9',
                assets: ['retrosharp-9.9.9-x86_64.AppImage', 'retrosharp-9.9.9-aarch64.AppImage', 'retrosharp-9.9.9-windows-x86_64.exe']
                    .map(name => ({ name, browser_download_url: `${base}/download/${name}` })),
            }));
        } else if (request.url?.startsWith('/download/')) {
            response.setHeader('Content-Length', Buffer.byteLength(fakeAppImage));
            response.end(fakeAppImage);
        } else {
            response.statusCode = 404;
            response.end();
        }
    });
    await new Promise<void>(resolve => server.listen(0, '127.0.0.1', resolve));
    const storage = fs.mkdtempSync(path.join(os.tmpdir(), 'retrosharp-install-'));
    try {
        const release = await fetchRelease(`http://127.0.0.1:${(server.address() as AddressInfo).port}/releases/latest`);
        const asset = standaloneAsset(release.assets, 'linux', process.arch === 'arm64' ? 'arm64' : 'x64')!;
        let reported = 0;

        const cli = await installStandalone(asset, release.version, storage, 'linux', received => { reported = received; });

        assert.equal(release.version, '9.9.9');
        assert.equal(cp.execFileSync(cli).toString().trim(), '9.9.9');
        assert.equal(reported, Buffer.byteLength(fakeAppImage));
        assert.ok(!fs.existsSync(path.join(storage, 'cli', '9.9.9', asset.name)), 'the AppImage is removed once extracted');
        assert.deepEqual(installedStandaloneVersions(storage), ['9.9.9']);
    } finally {
        server.close();
        fs.rmSync(storage, { recursive: true, force: true });
    }
});

test('installed versions list newest first', () => {
    const storage = fs.mkdtempSync(path.join(os.tmpdir(), 'retrosharp-versions-'));
    try {
        for (const version of ['0.0.99', '0.0.777', '0.0.100']) {
            fs.mkdirSync(path.join(storage, 'cli', version), { recursive: true });
        }

        assert.deepEqual(installedStandaloneVersions(storage), ['0.0.777', '0.0.100', '0.0.99']);
    } finally {
        fs.rmSync(storage, { recursive: true, force: true });
    }
});
