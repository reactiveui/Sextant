// Copyright (c) ReactiveUI and Contributors. All rights reserved.
// ReactiveUI and Contributors licenses this file to you under the MIT license.
// See the LICENSE file in the project root for full license information.

using System.Reactive.Concurrency;
using System.Reactive.Linq;
using System.Runtime.CompilerServices;
using CsCheck;
using Microsoft.Maui.Controls;
using Sextant.Mocks;
using MauiNavigation = Sextant.Maui.NavigationView;

namespace Sextant.Tests.Navigation;

/// <summary>
/// Checks a MAUI navigation view driven by a view stack service against a list model with random navigation.
/// A headless navigation page never raises its popped event, so page pops are covered by the lifecycle helper tests instead.
/// </summary>
[System.Diagnostics.DebuggerDisplay("MauiNavigationViewTests: {_runs}")]
public sealed class MauiNavigationViewTests
{
    /// <summary>The longest random operation sequence.</summary>
    private const int MaxOperations = 30;

    /// <summary>The number of generated cases the current test checked.</summary>
    private int _runs;

    /// <summary>The navigation operations a random sequence can contain.</summary>
    private enum NavigationOperation
    {
        /// <summary>Pushes a page.</summary>
        PushPage = 0,

        /// <summary>Pushes a page and replaces the stack.</summary>
        PushPageReset = 1,

        /// <summary>Pops every page except the first.</summary>
        PopToRoot = 2,

        /// <summary>Pushes a modal wrapped in a navigation page.</summary>
        PushModalWrapped = 3,

        /// <summary>Pushes a modal without a wrapper.</summary>
        PushModalPlain = 4,

        /// <summary>Pops the top modal.</summary>
        PopModal = 5,
    }

    /// <summary>Random navigation keeps the platform stacks, the service stacks and the lifecycle callbacks equal to a model.</summary>
    /// <returns>The asynchronous test.</returns>
    [Test]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Task RandomNavigationMatchesAListModel() =>
        RunProperty(
            Gen.Select(Gen.Enum<NavigationOperation>(), Gen.Bool, Gen.String, static (operation, noId, id) => new Step(operation, noId ? null : id)).Array[0, MaxOperations],
            CheckRandomNavigation);

    /// <summary>A missing view or a view that is not a page makes every push fail and changes nothing.</summary>
    /// <returns>The asynchronous test.</returns>
    [Test]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Task InvalidViewsAreRefusedWithoutChangingStacks() =>
        RunProperty(Gen.Select(Gen.String, Gen.Bool, Gen.Bool), CheckInvalidView);

    /// <summary>Disposing any number of times is safe and leaves no behavior behind.</summary>
    /// <returns>The asynchronous test.</returns>
    [Test]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Task DisposingRepeatedlyIsSafe() =>
        RunProperty(Gen.Int[1, MaxOperations], CheckDispose);

    /// <summary>Runs a random sequence against the service, the platform stacks and the model.</summary>
    /// <param name="steps">The operations to run.</param>
    /// <returns>A task that completes after the assertions.</returns>
    private static async Task CheckRandomNavigation(Step[] steps)
    {
        PlatformViewLocator locator = new() { Factory = static () => new MauiPage() };
        using MauiNavigation view = new(ImmediateScheduler.Instance, locator);
        using var service = new ParameterViewStackService(view, new ViewModelFactoryMock(), new Splat.WrappingFullLogger(new Splat.NullLogger()));
        NavigationModel model = new();
        foreach (var step in steps)
        {
            if (!model.CanApply(step.Operation))
            {
                continue;
            }

            await Apply(service, model, step);
            await model.AssertMatches(service, view);
        }

        await model.AssertCallbacks();
    }

    /// <summary>Runs one operation against the service and the model.</summary>
    /// <param name="service">The service under test.</param>
    /// <param name="model">The model.</param>
    /// <param name="step">The operation to run.</param>
    /// <returns>A task that completes after the operation.</returns>
    private static async Task Apply(ParameterViewStackService service, NavigationModel model, Step step)
    {
        switch (step.Operation)
        {
            case NavigationOperation.PushPage or NavigationOperation.PushPageReset:
            {
                IdModel viewModel = new(step.Id);
                var reset = step.Operation == NavigationOperation.PushPageReset;
                await service.PushPage(viewModel, null, reset, false);
                model.PushPage(viewModel, reset);
                break;
            }

            case NavigationOperation.PopToRoot:
            {
                await service.PopToRootPage(false);
                model.PopToRoot();
                break;
            }

            case NavigationOperation.PopModal:
            {
                await service.PopModal();
                model.PopModal();
                break;
            }

            default:
            {
                IdModel modal = new(step.Id);
                var wrapped = step.Operation == NavigationOperation.PushModalWrapped;
                await service.PushModal(modal, null, wrapped);
                model.PushModal(modal, wrapped);
                break;
            }
        }
    }

    /// <summary>Pushes through a locator that returns an unusable view and checks the failure and the stacks.</summary>
    /// <param name="input">The contract, whether the locator returns nothing, and whether to push a modal.</param>
    /// <returns>A task that completes after the assertions.</returns>
    private static async Task CheckInvalidView((string Contract, bool NoView, bool Modal) input)
    {
        PlatformViewLocator locator = new() { Factory = input.NoView ? static () => null : static () => new PageView() };
        using MauiNavigation view = new(ImmediateScheduler.Instance, locator);
        using var service = new ParameterViewStackService(view, new ViewModelFactoryMock(), new Splat.WrappingFullLogger(new Splat.NullLogger()));
        IdModel viewModel = new(null);
        var push = input.Modal ? service.PushModal(viewModel, input.Contract, true) : service.PushPage(viewModel, input.Contract, false, false);
        await Assert.That(async () => await push).Throws<InvalidOperationException>();
        await Assert.That((await service.PageStack.FirstAsync()).Count).IsEqualTo(0);
        await Assert.That((await service.ModalStack.FirstAsync()).Count).IsEqualTo(0);
        await Assert.That(view.Navigation.NavigationStack.Count).IsEqualTo(0);
        await Assert.That(view.Navigation.ModalStack.Count).IsEqualTo(0);
    }

    /// <summary>Disposes a view repeatedly.</summary>
    /// <param name="times">The number of times to dispose.</param>
    /// <returns>A task that completes after the assertions.</returns>
    private static async Task CheckDispose(int times)
    {
        MauiNavigation view = new(ImmediateScheduler.Instance, new PlatformViewLocator());
        for (var count = 0; count < times; count++)
        {
            await Assert.That(() => view.Dispose()).ThrowsNothing();
        }

        await Assert.That(view.Behaviors.Count).IsEqualTo(0);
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

    /// <summary>One random operation and the identifier of the view model it pushes.</summary>
    /// <param name="Operation">The operation to run.</param>
    /// <param name="Id">The view model identifier, which may be null or empty.</param>
    private readonly record struct Step(NavigationOperation Operation, string? Id);

    /// <summary>A model of the page and modal stacks and the callbacks each view model should have received.</summary>
    private sealed class NavigationModel
    {
        /// <summary>Every view model the model has seen.</summary>
        private readonly List<IdModel> _all = [];

        /// <summary>Gets the expected page stack.</summary>
        public List<IdModel> Pages { get; } = [];

        /// <summary>Gets the expected modal stack.</summary>
        public List<(IdModel ViewModel, bool Wrapped)> Modals { get; } = [];

        /// <summary>Checks whether an operation is valid for the current stacks.</summary>
        /// <param name="operation">The operation to check.</param>
        /// <returns>True when the operation has something to act on.</returns>
        public bool CanApply(NavigationOperation operation) => operation switch
        {
            NavigationOperation.PopToRoot => Pages.Count > 0,
            NavigationOperation.PopModal => Modals.Count > 0,
            _ => true,
        };

        /// <summary>Models a page push.</summary>
        /// <param name="viewModel">The pushed view model.</param>
        /// <param name="reset">Whether the stack is replaced.</param>
        public void PushPage(IdModel viewModel, bool reset)
        {
            _all.Add(viewModel);
            if (reset)
            {
                Pages.Clear();
            }

            Pages.Add(viewModel);
        }

        /// <summary>Models a modal push.</summary>
        /// <param name="viewModel">The pushed view model.</param>
        /// <param name="wrapped">Whether the modal sits inside a navigation page.</param>
        public void PushModal(IdModel viewModel, bool wrapped)
        {
            _all.Add(viewModel);
            Modals.Add((viewModel, wrapped));
        }

        /// <summary>Models popping every page but the first.</summary>
        public void PopToRoot()
        {
            for (var index = Pages.Count - 1; index > 0; index--)
            {
                Pages[index].ExpectedDestructions++;
            }

            Pages.RemoveRange(1, Pages.Count - 1);
        }

        /// <summary>Models popping the top modal.</summary>
        public void PopModal()
        {
            Modals[^1].ViewModel.ExpectedDestructions++;
            Modals.RemoveAt(Modals.Count - 1);
        }

        /// <summary>Checks the service stacks and the platform stacks equal the model.</summary>
        /// <param name="service">The service under test.</param>
        /// <param name="view">The MAUI navigation view.</param>
        /// <returns>A task that completes after the assertions.</returns>
        public async Task AssertMatches(ParameterViewStackService service, MauiNavigation view)
        {
            var servicePages = await service.PageStack.FirstAsync();
            var serviceModals = await service.ModalStack.FirstAsync();
            await Assert.That(servicePages.Count).IsEqualTo(Pages.Count);
            await Assert.That(view.Navigation.NavigationStack.Count).IsEqualTo(Pages.Count);
            for (var index = 0; index < Pages.Count; index++)
            {
                await Assert.That(servicePages[index]).IsSameReferenceAs(Pages[index]);
                await Assert.That(view.Navigation.NavigationStack[index].BindingContext).IsSameReferenceAs(Pages[index]);
                await Assert.That(view.Navigation.NavigationStack[index].Title).IsEqualTo(Pages[index].Id);
            }

            await Assert.That(serviceModals.Count).IsEqualTo(Modals.Count);
            await Assert.That(view.Navigation.ModalStack.Count).IsEqualTo(Modals.Count);
            for (var index = 0; index < Modals.Count; index++)
            {
                await AssertModal(serviceModals[index], view.Navigation.ModalStack[index], Modals[index]);
            }
        }

        /// <summary>Checks every view model received exactly the expected callbacks.</summary>
        /// <returns>A task that completes after the assertions.</returns>
        public async Task AssertCallbacks()
        {
            foreach (var viewModel in _all)
            {
                await Assert.That(viewModel.Destructions).IsEqualTo(viewModel.ExpectedDestructions);
            }
        }

        /// <summary>Checks one modal against its model entry.</summary>
        /// <param name="serviceModal">The modal in the service stack.</param>
        /// <param name="platformModal">The modal in the platform stack.</param>
        /// <param name="expected">The model entry.</param>
        /// <returns>A task that completes after the assertions.</returns>
        private static async Task AssertModal(IViewModel serviceModal, Page platformModal, (IdModel ViewModel, bool Wrapped) expected)
        {
            await Assert.That(serviceModal).IsSameReferenceAs(expected.ViewModel);
            var page = platformModal;
            if (platformModal is NavigationPage wrapper)
            {
                await Assert.That(expected.Wrapped).IsTrue();
                page = wrapper.RootPage;
            }
            else
            {
                await Assert.That(expected.Wrapped).IsFalse();
            }

            await Assert.That(page.BindingContext).IsSameReferenceAs(expected.ViewModel);
            await Assert.That(page.Title).IsEqualTo(expected.ViewModel.Id);
        }
    }

    /// <summary>A view model that records callbacks and the callbacks it should receive.</summary>
    /// <param name="id">The identifier, which may be null or empty.</param>
    private sealed class IdModel(string? id) : IViewModel, IDestructible
    {
        /// <inheritdoc/>
        public string? Id { get; } = id;

        /// <summary>Gets the number of destruction calls.</summary>
        public int Destructions { get; private set; }

        /// <summary>Gets or sets the number of destruction calls the model expects.</summary>
        public int ExpectedDestructions { get; set; }

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void Destroy() => Destructions++;
    }

    /// <summary>A MAUI page whose binding context follows its view model.</summary>
    private sealed class MauiPage : ContentPage, IViewFor
    {
        /// <inheritdoc />
        public object? ViewModel { get => BindingContext; set => BindingContext = value; }
    }
}
