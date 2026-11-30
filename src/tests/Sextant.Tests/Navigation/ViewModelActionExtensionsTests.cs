// Copyright (c) ReactiveUI and Contributors. All rights reserved.
// ReactiveUI and Contributors licenses this file to you under the MIT license.
// See the LICENSE file in the project root for full license information.

using System.Reactive;
using System.Reactive.Linq;
using System.Runtime.CompilerServices;
using CsCheck;

namespace Sextant.Tests;

/// <summary>Checks that a view model action runs once for a matching view model and never for another.</summary>
[System.Diagnostics.DebuggerDisplay("ViewModelActionExtensionsTests: {_runs}")]
public sealed class ViewModelActionExtensionsTests
{
    /// <summary>The number of generated cases the current test checked.</summary>
    private int _runs;

    /// <summary>The kinds of view model a test can create.</summary>
    private enum ViewModelKind
    {
        /// <summary>No lifecycle interfaces.</summary>
        Plain = 0,

        /// <summary>Can be destroyed.</summary>
        Destructible = 1,

        /// <summary>Is told when navigation completes.</summary>
        Navigated = 2,

        /// <summary>Takes part in full navigation.</summary>
        Navigable = 3,

        /// <summary>Takes part in full navigation and can be destroyed.</summary>
        NavigableDestructible = 4,
    }

    /// <summary>The action runs exactly once when the view model implements the requested interface, and the same view model comes back.</summary>
    /// <returns>The asynchronous test.</returns>
    [Test]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Task ActionsRunOnceForMatchingViewModels() =>
        RunProperty(Gen.Enum<ViewModelKind>(), CheckKind);

    /// <summary>A null action is refused for every kind of view model.</summary>
    /// <returns>The asynchronous test.</returns>
    [Test]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Task NullActionsAreRefused() =>
        RunProperty(Gen.Enum<ViewModelKind>(), CheckNullAction);

    /// <summary>Creates a view model of a kind.</summary>
    /// <param name="kind">The kind to create.</param>
    /// <returns>The view model.</returns>
    private static PlainViewModel Create(ViewModelKind kind) => kind switch
    {
        ViewModelKind.Destructible => new DestructibleViewModel(),
        ViewModelKind.Navigated => new NavigatedViewModel(),
        ViewModelKind.Navigable => new NavigableViewModel(),
        ViewModelKind.NavigableDestructible => new NavigableDestructibleViewModel(),
        _ => new PlainViewModel(),
    };

    /// <summary>Runs an action for three interfaces and checks it ran once only when the kind implements the interface.</summary>
    /// <param name="kind">The view model kind.</param>
    /// <returns>A task that completes after the assertions.</returns>
    private static async Task CheckKind(ViewModelKind kind)
    {
        var viewModel = Create(kind);
        var destroyed = 0;
        var navigated = 0;
        var navigable = 0;
        await Assert.That(viewModel.InvokeViewModelAction<IDestructible>(_ => destroyed++)).IsSameReferenceAs(viewModel);
        await Assert.That(viewModel.InvokeViewModelAction<INavigated>(_ => navigated++)).IsSameReferenceAs(viewModel);
        await Assert.That(viewModel.InvokeViewModelAction<INavigable>(_ => navigable++)).IsSameReferenceAs(viewModel);
        await Assert.That(destroyed).IsEqualTo(kind is ViewModelKind.Destructible or ViewModelKind.NavigableDestructible ? 1 : 0);
        await Assert.That(navigated).IsEqualTo(kind is ViewModelKind.Navigated or ViewModelKind.Navigable or ViewModelKind.NavigableDestructible ? 1 : 0);
        await Assert.That(navigable).IsEqualTo(kind is ViewModelKind.Navigable or ViewModelKind.NavigableDestructible ? 1 : 0);
    }

    /// <summary>Checks a null action throws.</summary>
    /// <param name="kind">The view model kind.</param>
    /// <returns>A task that completes after the assertions.</returns>
    private static async Task CheckNullAction(ViewModelKind kind)
    {
        var viewModel = Create(kind);
        await Assert.That(() => viewModel.InvokeViewModelAction<IDestructible>(null!)).Throws<ArgumentNullException>();
    }

    /// <summary>Runs a property and checks that at least one generated case was tested.</summary>
    /// <typeparam name="T">The generated case type.</typeparam>
    /// <param name="generator">The case generator.</param>
    /// <param name="check">The property to check for each case.</param>
    /// <returns>A task that completes after the property was checked.</returns>
    private async Task RunProperty<T>(Gen<T> generator, Func<T, Task> check)
    {
        await generator.SampleAsync(state =>
        {
            _ = Interlocked.Increment(ref _runs);
            return check(state);
        });
        await Assert.That(Volatile.Read(ref _runs)).IsGreaterThan(0);
    }

    /// <summary>A view model without lifecycle interfaces.</summary>
    private class PlainViewModel : IViewModel
    {
        /// <inheritdoc/>
        public string? Id => null;
    }

    /// <summary>A view model that can be destroyed.</summary>
    private sealed class DestructibleViewModel : PlainViewModel, IDestructible
    {
        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void Destroy()
        {
            // Nothing to release.
        }
    }

    /// <summary>A view model that is told when navigation completes.</summary>
    private sealed class NavigatedViewModel : PlainViewModel, INavigated
    {
        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public IObservable<Unit> WhenNavigatedTo(INavigationParameter parameter) => Observable.Return(Unit.Default);

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public IObservable<Unit> WhenNavigatedFrom(INavigationParameter parameter) => WhenNavigatedTo(parameter);
    }

    /// <summary>A view model that takes part in full navigation.</summary>
    private class NavigableViewModel : PlainViewModel, INavigable
    {
        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public IObservable<Unit> WhenNavigatingTo(INavigationParameter parameter) => Observable.Return(Unit.Default);

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public IObservable<Unit> WhenNavigatedTo(INavigationParameter parameter) => WhenNavigatingTo(parameter);

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public IObservable<Unit> WhenNavigatedFrom(INavigationParameter parameter) => WhenNavigatedTo(parameter);
    }

    /// <summary>A navigable view model that can also be destroyed.</summary>
    private sealed class NavigableDestructibleViewModel : NavigableViewModel, IDestructible
    {
        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void Destroy()
        {
            // Nothing to release.
        }
    }
}
