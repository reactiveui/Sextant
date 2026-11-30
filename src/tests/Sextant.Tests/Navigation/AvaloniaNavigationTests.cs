// Copyright (c) ReactiveUI and Contributors. All rights reserved.
// ReactiveUI and Contributors licenses this file to you under the MIT license.
// See the LICENSE file in the project root for full license information.

using System.Reactive.Concurrency;
using System.Reactive.Linq;
using System.Runtime.CompilerServices;
using Avalonia.Animation;
using Avalonia.Controls;
using CsCheck;
using Sextant.Mocks;
using AvaloniaGrid = Avalonia.Controls.Grid;
using AvaloniaView = Sextant.Avalonia.NavigationView;

namespace Sextant.Tests.Navigation;

/// <summary>Checks the Avalonia navigation layer and view against list models with random navigation.</summary>
[System.Diagnostics.DebuggerDisplay("AvaloniaNavigationTests: {_runs}")]
public sealed class AvaloniaNavigationTests
{
    /// <summary>The longest random operation sequence.</summary>
    private const int MaxOperations = 30;

    /// <summary>The number of generated cases the current test checked.</summary>
    private int _runs;

    /// <summary>The operations a random sequence can contain.</summary>
    private enum LayerOperation
    {
        /// <summary>Adds a view.</summary>
        Push = 0,

        /// <summary>Adds a view after clearing the stack.</summary>
        PushReset = 1,

        /// <summary>Removes the top view.</summary>
        Pop = 2,

        /// <summary>Removes every view except the first.</summary>
        PopToRoot = 3,
    }

    /// <summary>The operations a random view sequence can contain.</summary>
    private enum ViewOperation
    {
        /// <summary>Pushes a page.</summary>
        PushPage = 0,

        /// <summary>Pushes a page and replaces the stack.</summary>
        PushPageReset = 1,

        /// <summary>Pops the top page.</summary>
        PopPage = 2,

        /// <summary>Pops every page except the first.</summary>
        PopToRoot = 3,

        /// <summary>Pushes a modal.</summary>
        PushModal = 4,

        /// <summary>Pops the top modal.</summary>
        PopModal = 5,
    }

    /// <summary>Random layer operations keep the content, visibility and count notifications equal to a list model.</summary>
    /// <returns>The asynchronous test.</returns>
    [Test]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Task LayerMatchesAListModel() =>
        RunProperty(Gen.Enum<LayerOperation>().Array[0, MaxOperations], CheckLayer);

    /// <summary>Toggling animations switches between the original transition and none.</summary>
    /// <returns>The asynchronous test.</returns>
    [Test]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Task AnimationTogglesRestoreTheOriginalTransition() =>
        RunProperty(Gen.Bool.Array[0, MaxOperations], CheckToggles);

    /// <summary>A view driven by a service keeps both layers equal to the service stacks and the model.</summary>
    /// <returns>The asynchronous test.</returns>
    [Test]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Task ViewMatchesTheServiceStacks() =>
        RunProperty(Gen.Select(Gen.Enum<ViewOperation>(), Gen.Bool).Array[0, MaxOperations], CheckView);

    /// <summary>Runs layer operations against the layer and a list model.</summary>
    /// <param name="operations">The operations to run.</param>
    /// <returns>A task that completes after the assertions.</returns>
    private static async Task CheckLayer(LayerOperation[] operations)
    {
        AvaloniaView.Navigation layer = new();
        List<int> seen = [];
        List<int> expected = [0];
        using var subscription = layer.CountChanged.Subscribe(seen.Add);
        List<AvaloniaPage> model = [];
        foreach (var operation in operations)
        {
            if (operation is LayerOperation.Pop or LayerOperation.PopToRoot && model.Count == 0)
            {
                await Assert.That(layer.Pop).Throws<ArgumentOutOfRangeException>();
                await Assert.That(layer.PopToRoot).Throws<ArgumentOutOfRangeException>();
            }
            else
            {
                await ApplyLayer(layer, model, expected, operation);
            }

            await Assert.That(layer.Control.Content).IsSameReferenceAs(model.Count == 0 ? null : model[^1]);
            await Assert.That(layer.IsVisible).IsEqualTo(model.Count > 1);
            await Assert.That(seen.Count).IsEqualTo(expected.Count);
            for (var index = 0; index < expected.Count; index++)
            {
                await Assert.That(seen[index]).IsEqualTo(expected[index]);
            }
        }
    }

    /// <summary>Applies one operation to the layer and the model.</summary>
    /// <param name="layer">The layer under test.</param>
    /// <param name="model">The expected stack.</param>
    /// <param name="expected">The expected count notifications.</param>
    /// <param name="operation">The operation to run.</param>
    /// <returns>A task that completes after the operation.</returns>
    private static async Task ApplyLayer(AvaloniaView.Navigation layer, List<AvaloniaPage> model, List<int> expected, LayerOperation operation)
    {
        switch (operation)
        {
            case LayerOperation.Push or LayerOperation.PushReset:
            {
                AvaloniaPage view = new();
                var reset = operation == LayerOperation.PushReset;
                layer.Push(view, reset);
                if (reset)
                {
                    model.Clear();
                    expected.Add(0);
                }

                model.Add(view);
                expected.Add(model.Count);
                break;
            }

            case LayerOperation.Pop:
            {
                var removed = layer.Pop();
                await Assert.That(removed).IsSameReferenceAs(model[^1]);
                model.RemoveAt(model.Count - 1);
                expected.Add(model.Count);
                break;
            }

            default:
            {
                layer.PopToRoot();
                model.RemoveRange(1, model.Count - 1);
                expected.Add(0);
                expected.Add(1);
                break;
            }
        }
    }

    /// <summary>Toggles animations randomly and checks the transition each time.</summary>
    /// <param name="toggles">The value passed to each toggle.</param>
    /// <returns>A task that completes after the assertions.</returns>
    private static async Task CheckToggles(bool[] toggles)
    {
        var original = new TransitioningContentControl().PageTransition;
        AvaloniaView.Navigation layer = new();
        foreach (var enable in toggles)
        {
            layer.ToggleAnimations(enable);
            await Assert.That(layer.Control.PageTransition).IsSameReferenceAs(enable ? original : null);
        }
    }

    /// <summary>Runs view operations through a service and compares the stacks, layers and animation state with the model.</summary>
    /// <param name="operations">The operation and animate flag of each step.</param>
    /// <returns>A task that completes after the assertions.</returns>
    private static async Task CheckView((ViewOperation Operation, bool Animate)[] operations)
    {
        PlatformViewLocator locator = new() { Factory = static () => new AvaloniaPage() };
        AvaloniaView view = new(ImmediateScheduler.Instance, locator);
        using var service = new ParameterViewStackService(view, new ViewModelFactoryMock(), new Splat.WrappingFullLogger(new Splat.NullLogger()));
        var original = new TransitioningContentControl().PageTransition;
        var layers = (AvaloniaGrid)view.Content!;
        var pageControl = (TransitioningContentControl)((AvaloniaGrid)layers.Children[0]).Children[0];
        var modalControl = (TransitioningContentControl)((AvaloniaGrid)layers.Children[1]).Children[0];
        List<IdModel> pages = [];
        List<IdModel> modals = [];
        foreach (var (operation, animate) in operations)
        {
            if (!CanApply(operation, pages.Count, modals.Count))
            {
                continue;
            }

            var animated = animate && modals.Count <= 1;
            var pagesTouched = await Apply(service, pages, modals, operation, animate);
            if (pagesTouched)
            {
                await Assert.That(pageControl.PageTransition).IsSameReferenceAs(animated ? original : null);
            }

            await AssertStacks(service, pages, modals);
            await AssertLayer(pageControl, pages);
            await AssertLayer(modalControl, modals);
        }
    }

    /// <summary>Checks whether a view operation has something to act on.</summary>
    /// <param name="operation">The operation to check.</param>
    /// <param name="pages">The page count.</param>
    /// <param name="modals">The modal count.</param>
    /// <returns>True when the operation is valid.</returns>
    private static bool CanApply(ViewOperation operation, int pages, int modals) => operation switch
    {
        ViewOperation.PopPage or ViewOperation.PopToRoot => pages > 0,
        ViewOperation.PopModal => modals > 0,
        _ => true,
    };

    /// <summary>Applies one view operation to the service and the model.</summary>
    /// <param name="service">The service under test.</param>
    /// <param name="pages">The expected page stack.</param>
    /// <param name="modals">The expected modal stack.</param>
    /// <param name="operation">The operation to run.</param>
    /// <param name="animate">The animate flag.</param>
    /// <returns>True when the operation touched the page layer.</returns>
    private static async Task<bool> Apply(ParameterViewStackService service, List<IdModel> pages, List<IdModel> modals, ViewOperation operation, bool animate)
    {
        switch (operation)
        {
            case ViewOperation.PushPage or ViewOperation.PushPageReset:
            {
                IdModel viewModel = new();
                var reset = operation == ViewOperation.PushPageReset;
                await service.PushPage(viewModel, null, reset, animate);
                if (reset)
                {
                    pages.Clear();
                }

                pages.Add(viewModel);
                return true;
            }

            case ViewOperation.PopPage:
            {
                await service.PopPage(animate);
                pages.RemoveAt(pages.Count - 1);
                return true;
            }

            case ViewOperation.PopToRoot:
            {
                await service.PopToRootPage(animate);
                pages.RemoveRange(1, pages.Count - 1);
                return true;
            }

            case ViewOperation.PushModal:
            {
                IdModel viewModel = new();
                await service.PushModal(viewModel, null, false);
                modals.Add(viewModel);
                return false;
            }

            default:
            {
                await service.PopModal();
                modals.RemoveAt(modals.Count - 1);
                return false;
            }
        }
    }

    /// <summary>Checks the service stacks equal the model.</summary>
    /// <param name="service">The service under test.</param>
    /// <param name="pages">The expected page stack.</param>
    /// <param name="modals">The expected modal stack.</param>
    /// <returns>A task that completes after the assertions.</returns>
    private static async Task AssertStacks(ParameterViewStackService service, List<IdModel> pages, List<IdModel> modals)
    {
        var servicePages = await service.PageStack.FirstAsync();
        var serviceModals = await service.ModalStack.FirstAsync();
        await Assert.That(servicePages.Count).IsEqualTo(pages.Count);
        await Assert.That(serviceModals.Count).IsEqualTo(modals.Count);
        for (var index = 0; index < pages.Count; index++)
        {
            await Assert.That(servicePages[index]).IsSameReferenceAs(pages[index]);
        }

        for (var index = 0; index < modals.Count; index++)
        {
            await Assert.That(serviceModals[index]).IsSameReferenceAs(modals[index]);
        }
    }

    /// <summary>Checks a layer shows the top view model of a stack, or nothing.</summary>
    /// <param name="control">The layer control.</param>
    /// <param name="stack">The expected stack.</param>
    /// <returns>A task that completes after the assertions.</returns>
    private static async Task AssertLayer(TransitioningContentControl control, List<IdModel> stack)
    {
        if (stack.Count == 0)
        {
            await Assert.That(control.Content).IsNull();
            return;
        }

        await Assert.That(((IViewFor)control.Content!).ViewModel).IsSameReferenceAs(stack[^1]);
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

    /// <summary>A view model with no behavior.</summary>
    private sealed class IdModel : IViewModel
    {
        /// <inheritdoc/>
        public string? Id => null;
    }

    /// <summary>An Avalonia control whose data context follows its view model.</summary>
    private sealed class AvaloniaPage : ContentControl, IViewFor
    {
        /// <inheritdoc />
        public object? ViewModel { get => DataContext; set => DataContext = value; }
    }
}
