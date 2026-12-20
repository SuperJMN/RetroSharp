import * as assert from 'node:assert/strict';
import { test } from 'node:test';
import { CommandEnvironment, resolveCommand } from '../../src/serverCommand';

function environment(platform: NodeJS.Platform, pathVariable: string, files: string[], pathExtensions?: string): CommandEnvironment {
    // Windows file names ignore case, as `PATHEXT` lists them in upper case.
    const key = (name: string) => platform === 'win32' ? name.toLowerCase() : name;
    return { platform, pathVariable, pathExtensions, isFile: candidate => files.map(key).includes(key(candidate)) };
}

test('a bare name is found on PATH', () => {
    const found = resolveCommand('retrosharp', environment('linux', '/usr/bin:/home/me/.dotnet/tools', ['/home/me/.dotnet/tools/retrosharp']));

    assert.equal(found, '/home/me/.dotnet/tools/retrosharp');
});

test('a name missing from PATH is not found', () => {
    assert.equal(resolveCommand('retrosharp', environment('linux', '/usr/bin', [])), undefined);
});

test('a path is used as it is', () => {
    const found = resolveCommand('/opt/retrosharp/retrosharp', environment('linux', '', ['/opt/retrosharp/retrosharp']));

    assert.equal(found, '/opt/retrosharp/retrosharp');
});

test('a missing path is not found', () => {
    assert.equal(resolveCommand('./bin/retrosharp', environment('linux', '/usr/bin', [])), undefined);
});

test('Windows tries the PATHEXT extensions', () => {
    const found = resolveCommand('retrosharp', environment('win32', 'C:\\Windows;C:\\Users\\me\\.dotnet\\tools', ['C:\\Users\\me\\.dotnet\\tools\\retrosharp.exe'], '.COM;.EXE'));

    assert.equal(found?.toLowerCase(), 'c:\\users\\me\\.dotnet\\tools\\retrosharp.exe');
});

test('an empty command is not found', () => {
    assert.equal(resolveCommand('  ', environment('linux', '/usr/bin', [])), undefined);
});
