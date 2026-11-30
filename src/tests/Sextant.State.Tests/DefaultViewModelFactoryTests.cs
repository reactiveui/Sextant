// Copyright (c) ReactiveUI and Contributors. All rights reserved.
// ReactiveUI and Contributors licenses this file to you under the MIT license.
// See the LICENSE file in the project root for full license information.

using System.Runtime.CompilerServices;
using CsCheck;
using Splat;

namespace Sextant.Tests;

/// <summary>Checks view model registration and creation with random contract strings against a dictionary model.</summary>
[System.Diagnostics.DebuggerDisplay("DefaultViewModelFactoryTests: {_runs}")]
public sealed class DefaultViewModelFactoryTests
{
    /// <summary>The most registrations or probes in a random sequence.</summary>
    private const int MaxContracts = 20;

    /// <summary>The number of generated cases the current test checked.</summary>
    private int _runs;

    /// <summary>Gets a generator for contracts that may be null.</summary>
    private static Gen<string?> ContractGen => Gen.Select(Gen.Bool, Gen.String, static (isNull, text) => isNull ? null : text);

    /// <summary>Random registrations resolve per contract with the last registration winning, and other contracts are refused.</summary>
    /// <returns>The asynchronous test.</returns>
    [Test]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Task CreateMatchesADictionaryOfRegistrations() =>
        RunProperty(Gen.Select(Gen.Select(Gen.Bool, Gen.Bool, Gen.Bool, Gen.String, ToRegistration).Array[0, MaxContracts], ContractGen.Array[0, MaxContracts]), CheckRegistrations);

    /// <summary>Every registration overload returns the same resolver, and null arguments are refused.</summary>
    /// <returns>The asynchronous test.</returns>
    [Test]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Task RegistrationReturnsTheSameResolver() =>
        RunProperty(ContractGen, CheckFluentRegistration);

    /// <summary>Builds a registration from random values.</summary>
    /// <param name="isNull">Whether the contract is null.</param>
    /// <param name="useFactory">Whether to register a factory instead of an instance.</param>
    /// <param name="_">An unused value that adds variety to the shrunk cases.</param>
    /// <param name="text">The contract text.</param>
    /// <returns>The registration.</returns>
    private static Registration ToRegistration(bool isNull, bool useFactory, bool _, string text) => new(isNull ? null : text, useFactory);

    /// <summary>Registers view models under random contracts and checks creation against the model.</summary>
    /// <param name="input">The registrations to make and the contracts to look up.</param>
    /// <returns>A task that completes after the assertions.</returns>
    private static async Task CheckRegistrations((Registration[] Registrations, string?[] Probes) input)
    {
        using ModernDependencyResolver resolver = new();
        AppLocator.SetLocator(resolver);
        DefaultViewModelFactory factory = new();
        Dictionary<string, (int Tag, TaggedViewModel? Instance)> model = [];
        for (var tag = 0; tag < input.Registrations.Length; tag++)
        {
            var (contract, useFactory) = input.Registrations[tag];
            if (useFactory)
            {
                var factoryTag = tag;
                _ = resolver.RegisterViewModel(() => new TaggedViewModel(factoryTag), contract);
                model[contract ?? string.Empty] = (tag, null);
                continue;
            }

            TaggedViewModel instance = new(tag);
            _ = resolver.RegisterViewModel(instance, contract);
            model[contract ?? string.Empty] = (tag, instance);
        }

        foreach (var contract in input.Probes)
        {
            await AssertCreate(factory, model, contract);
        }
    }

    /// <summary>Checks one lookup against the model.</summary>
    /// <param name="factory">The factory under test.</param>
    /// <param name="model">The model of registrations.</param>
    /// <param name="contract">The contract to look up.</param>
    /// <returns>A task that completes after the assertions.</returns>
    private static async Task AssertCreate(DefaultViewModelFactory factory, Dictionary<string, (int Tag, TaggedViewModel? Instance)> model, string? contract)
    {
        if (!model.TryGetValue(contract ?? string.Empty, out var expected))
        {
            var exception = await Assert.That(() => factory.Create(typeof(TaggedViewModel), contract)).Throws<InvalidOperationException>();
            await Assert.That(exception!.Message).Contains(nameof(TaggedViewModel));
            await Assert.That(() => factory.Create<TaggedViewModel>(contract)).Throws<InvalidOperationException>();
            return;
        }

        var created = (TaggedViewModel)factory.Create(typeof(TaggedViewModel), contract);
        await Assert.That(created.Tag).IsEqualTo(expected.Tag);
        if (expected.Instance is not null)
        {
            await Assert.That(created).IsSameReferenceAs(expected.Instance);
            await Assert.That(factory.Create<TaggedViewModel>(contract)).IsSameReferenceAs(expected.Instance);
            return;
        }

        await Assert.That(factory.Create<TaggedViewModel>(contract).Tag).IsEqualTo(expected.Tag);
    }

    /// <summary>Checks that registration overloads chain and that a null type or argument is refused.</summary>
    /// <param name="contract">The contract to register under.</param>
    /// <returns>A task that completes after the assertions.</returns>
    private static async Task CheckFluentRegistration(string? contract)
    {
        using ModernDependencyResolver resolver = new();
        AppLocator.SetLocator(resolver);
        TaggedViewModel instance = new(0);
        await Assert.That(resolver.RegisterViewModel(instance)).IsSameReferenceAs(resolver);
        await Assert.That(resolver.RegisterViewModel(instance, contract)).IsSameReferenceAs(resolver);
        await Assert.That(resolver.RegisterViewModel(() => instance)).IsSameReferenceAs(resolver);
        await Assert.That(resolver.RegisterViewModel(() => instance, contract)).IsSameReferenceAs(resolver);
        await Assert.That(() => resolver.RegisterViewModel((TaggedViewModel)null!, contract)).Throws<ArgumentNullException>();
        await Assert.That(() => resolver.RegisterViewModel((Func<TaggedViewModel>)null!, contract)).Throws<ArgumentNullException>();
        await Assert.That(() => new DefaultViewModelFactory().Create(null!, contract)).Throws<ArgumentNullException>();
    }

    /// <summary>Runs a property one case at a time, because the service locator is global, and checks that a case was tested.</summary>
    /// <typeparam name="T">The generated case type.</typeparam>
    /// <param name="generator">The case generator.</param>
    /// <param name="check">The property to check for each case.</param>
    /// <returns>A task that completes after the property was checked.</returns>
    private async Task RunProperty<T>(Gen<T> generator, Func<T, Task> check)
    {
        await generator.SampleAsync(
            state =>
            {
                _ = Interlocked.Increment(ref _runs);
                return check(state);
            },
            threads: 1);
        await Assert.That(Volatile.Read(ref _runs)).IsGreaterThan(0);
    }

    /// <summary>One random registration.</summary>
    /// <param name="Contract">The contract, which may be null.</param>
    /// <param name="UseFactory">Whether a factory is registered instead of an instance.</param>
    private readonly record struct Registration(string? Contract, bool UseFactory);

    /// <summary>A view model that carries the number of the registration that produced it.</summary>
    /// <param name="tag">The registration number.</param>
    private sealed class TaggedViewModel(int tag) : IViewModel
    {
        /// <summary>Gets the registration number.</summary>
        public int Tag { get; } = tag;

        /// <inheritdoc/>
        public string? Id => null;
    }
}
