import * as assert from 'node:assert/strict';
import * as path from 'node:path';
import { test } from 'node:test';
import { detectEmulator, emulatorInvocation, systemOpener, writtenRom } from '../../src/launch';

test('the ROM is the one the build reports, resolved against the folder it ran in', () => {
    const cwd = path.resolve('/games/runner');
    const output = 'warning: something\nWrote Game Boy ROM: bin/runner.gb\n';

    assert.equal(writtenRom(output, cwd), path.join(cwd, 'bin', 'runner.gb'));
    assert.equal(writtenRom('Wrote Master System ROM: /tmp/s.sms', cwd), path.resolve('/tmp/s.sms'));
    assert.equal(writtenRom('Use of undeclared variable \'x\'.', cwd), undefined);
});

test('the ROM goes where ${rom} stands, or last', () => {
    assert.deepEqual(emulatorInvocation('mgba-qt -3', '/r/game.gb'), { command: 'mgba-qt', args: ['-3', '/r/game.gb'] });
    assert.deepEqual(emulatorInvocation('java -jar "/opt/Emulicious/Emulicious.jar" ${rom} -scale 3', '/r/a b.sms'),
        { command: 'java', args: ['-jar', '/opt/Emulicious/Emulicious.jar', '/r/a b.sms', '-scale', '3'] });
    assert.deepEqual(emulatorInvocation('"C:\\Program Files\\Mesen\\Mesen.exe"', 'C:\\r\\g.nes'),
        { command: 'C:\\Program Files\\Mesen\\Mesen.exe', args: ['C:\\r\\g.nes'] });
    assert.equal(emulatorInvocation('   ', '/r/game.gb'), undefined);
});

test('the system opens a ROM with the application associated with it', () => {
    assert.deepEqual(systemOpener('linux', '/r/game.gb'), { command: 'xdg-open', args: ['/r/game.gb'] });
    assert.deepEqual(systemOpener('darwin', '/r/game.gb'), { command: 'open', args: ['/r/game.gb'] });
    assert.deepEqual(systemOpener('win32', 'C:\\r\\game.nes'), { command: 'cmd.exe', args: ['/d', '/s', '/c', 'start "" "C:\\r\\game.nes"'] });
});

test('detection tries the known emulators of the target in order', () => {
    const installed = new Set(['fceux', 'ares']);

    assert.equal(detectEmulator('nes', command => installed.has(command)), 'fceux');
    assert.equal(detectEmulator('gb', command => installed.has(command)), 'ares');
    assert.equal(detectEmulator('gb', () => false), undefined);
    assert.equal(detectEmulator('c64', () => true), undefined);
});
