import * as assert from 'node:assert/strict';
import * as path from 'node:path';
import { test } from 'node:test';
import { dotnetToolCli, installRoute, parseTemplates, standaloneAsset, standaloneCli, updateRoute, versionOfTag } from '../../src/cliInstall';

const assets = [
    'retrosharp-0.0.777-aarch64.AppImage',
    'retrosharp-0.0.777-linux-x86_64.deb',
    'retrosharp-0.0.777-macos-arm64.dmg',
    'retrosharp-0.0.777-windows-arm64.exe',
    'retrosharp-0.0.777-windows-x86_64.exe',
    'retrosharp-0.0.777-x86_64.AppImage',
].map(name => ({ name, url: `https://example.test/${name}` }));

test('the standalone build is the AppImage on Linux and the EXE on Windows, per architecture', () => {
    assert.equal(standaloneAsset(assets, 'linux', 'x64')?.name, 'retrosharp-0.0.777-x86_64.AppImage');
    assert.equal(standaloneAsset(assets, 'linux', 'arm64')?.name, 'retrosharp-0.0.777-aarch64.AppImage');
    assert.equal(standaloneAsset(assets, 'win32', 'x64')?.name, 'retrosharp-0.0.777-windows-x86_64.exe');
    assert.equal(standaloneAsset(assets, 'win32', 'arm64')?.name, 'retrosharp-0.0.777-windows-arm64.exe');
    assert.equal(standaloneAsset(assets, 'darwin', 'arm64'), undefined);
    assert.equal(standaloneAsset([], 'linux', 'x64'), undefined);
});

test('.NET installs the tool anywhere; without it Linux and Windows take the standalone build and macOS the guide', () => {
    assert.equal(installRoute('darwin', 'arm64', true), 'dotnet-tool');
    assert.equal(installRoute('linux', 'x64', false), 'standalone');
    assert.equal(installRoute('win32', 'arm64', false), 'standalone');
    assert.equal(installRoute('darwin', 'arm64', false), 'manual');
    assert.equal(installRoute('linux', 'ia32', false), 'manual');
});

test('an update goes the way the CLI was installed', () => {
    const home = path.resolve('/home/ana');
    const storage = path.resolve('/home/ana/.config/Code/User/globalStorage/superjmn.retrosharp');

    assert.equal(updateRoute(dotnetToolCli(home, 'linux'), home, storage), 'dotnet-tool');
    assert.equal(updateRoute(standaloneCli(storage, '0.0.777', 'linux'), home, storage), 'standalone');
    assert.equal(updateRoute(path.resolve('/usr/bin/retrosharp'), home, storage), 'manual');
});

test('installed CLIs live where .NET and the extracted release put them', () => {
    const storage = path.resolve('/storage');

    assert.equal(standaloneCli(storage, '0.0.777', 'linux'), path.join(storage, 'cli', '0.0.777', 'squashfs-root', 'usr', 'bin', 'retrosharp'));
    assert.equal(standaloneCli(storage, '0.0.777', 'win32'), path.join(storage, 'cli', '0.0.777', 'retrosharp.exe'));
    assert.equal(dotnetToolCli(path.resolve('/h'), 'win32'), path.join(path.resolve('/h'), '.dotnet', 'tools', 'retrosharp.exe'));
    assert.equal(versionOfTag('v0.0.777'), '0.0.777');
});

test('templates are read from the CLI listing', () => {
    assert.deepEqual(parseTemplates('platformer - RetroSharp platformer\nminimal - RetroSharp minimal game\n\n'), [
        { name: 'platformer', description: 'RetroSharp platformer' },
        { name: 'minimal', description: 'RetroSharp minimal game' },
    ]);
});
