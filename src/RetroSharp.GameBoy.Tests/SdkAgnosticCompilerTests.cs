namespace RetroSharp.GameBoy.Tests;

using RetroSharp.Core;
using RetroSharp.GameBoy;
using RetroSharp.Sdk;
using RetroSharp.TestSupport;
using Xunit;

public sealed class SdkAgnosticCompilerTests
{
    [Fact]
    public void Sdk_source_merge_does_not_autoimport_portable2d_without_a_declared_library()
    {
        var merged = SdkLibrarySource.Merge(
            GameBoyTarget.Intrinsics,
            SdkProjectSources.Plain([new PhysicalNamespaceSourceFile("main.rcs", "void Main() {\n}\n")]));

        Assert.Equal(["Main"], merged.Program.Functions.Select(function => function.Name));
    }

    [Fact]
    public void Game_boy_test_host_supplies_portable2d_only_when_its_registry_is_not_overridden()
    {
        const string source = "void Main() { Video.WaitVBlank(); }";

        Assert.NotEmpty(ExplicitPortable2DTestHost.GameBoy.CompileSource(source));
        Assert.NotEmpty(GameBoyRomCompiler.CompileSource(source));
        var exception = DiagnosticAssert.Throws(() =>
            ExplicitPortable2DTestHost.GameBoy.CompileSource(
                source,
                sdkLibraryRegistry: SdkLibraryRegistry.Default),
            DiagnosticCodes.UndeclaredVariable,
            source,
            "Video");

        Assert.Equal("Use of undeclared name 'Video' in 'Main'; no variable, type or namespace of that name is in scope: a function sees its parameters, its locals, the members of its declaring type and the program's top-level names, not the variables of the functions that call it. Pass it as a parameter, declare it or import the namespace that declares it.", exception.Message);
        var adapterException = DiagnosticAssert.ThrowsCode(() =>
            GameBoyRomCompiler.CompileSource(source, sdkLibraryRegistry: SdkLibraryRegistry.Default), DiagnosticCodes.UndeclaredVariable);
        Assert.Equal(exception.Message, adapterException.Message);
    }

    [Theory]
    [InlineData("button_just_pressed")]
    [InlineData("button_just_released")]
    [InlineData("button_hold_ticks")]
    public void Game_boy_catalog_does_not_own_portable_button_queries(string intrinsicId)
    {
        Assert.False(GameBoyTarget.Intrinsics.TryResolve(intrinsicId, out _));
    }
}
