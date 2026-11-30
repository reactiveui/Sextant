// Copyright (c) ReactiveUI and Contributors. All rights reserved.
// ReactiveUI and Contributors licenses this file to you under the MIT license.
// See the LICENSE file in the project root for full license information.

using System.Collections.Immutable;
using System.Globalization;
using System.Reactive;
using System.Reactive.Concurrency;
using System.Reactive.Linq;
using System.Reactive.Subjects;
using System.Runtime.CompilerServices;
using CsCheck;
using Sextant.Mocks;

namespace Sextant.Tests;

/// <summary>Checks <see cref="ViewStackServiceBase"/> against a simple list model with random navigation.</summary>
[System.Diagnostics.DebuggerDisplay("ViewStackServiceBaseTests: {_runs}")]
public sealed class ViewStackServiceBaseTests
{
    /// <summary>The longest random operation sequence.</summary>
    private const int MaxOperations = 40;

    /// <summary>The longest random stack.</summary>
    private const int MaxStackSize = 30;

    /// <summary>The contract used for contract-carrying pushes.</summary>
    private const string Contract = "contract";

    /// <summary>The number of notifications each push and pop produces beyond the initial value.</summary>
    private const int NotificationsPerChange = 2;

    /// <summary>The number of generated cases the current test checked.</summary>
    private int _runs;

    /// <summary>The navigation operations a random sequence can contain.</summary>
    private enum Operation
    {
        /// <summary>Pushes a page view model.</summary>
        PushPage = 0,

        /// <summary>Pushes a page view model and resets the stack.</summary>
        PushPageReset = 1,

        /// <summary>Pushes a modal view model.</summary>
        PushModal = 2,

        /// <summary>Pushes a page created from its type.</summary>
        PushPageByType = 3,

        /// <summary>Pushes a modal created from its type.</summary>
        PushModalByType = 4,

        /// <summary>Pushes a page created from a generic type and resets the stack.</summary>
        PushPageGeneric = 5,

        /// <summary>Pushes a modal created from a generic type.</summary>
        PushModalGeneric = 6,

        /// <summary>Pops the top page.</summary>
        PopPage = 7,

        /// <summary>Pops the top modal.</summary>
        PopModal = 8,

        /// <summary>Pops every page above the root.</summary>
        PopToRoot = 9,
    }

    /// <summary>Random page and modal navigation leaves both stacks equal to a list model and destroys what was popped.</summary>
    /// <returns>The asynchronous test.</returns>
    [Test]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Task RandomNavigationMatchesAListModel() => Run(Gen.Enum<Operation>().Array[0, MaxOperations], CheckRandomNavigation);

    /// <summary>An observed page stack only changes when the view reports the top page as popped.</summary>
    /// <returns>The asynchronous test.</returns>
    [Test]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Task PagePoppedOnlyRemovesTheTopPage() =>
        Run(Gen.Select(Gen.Int[0, MaxStackSize], Gen.Int[0, MaxStackSize].Array[0, MaxOperations]), CheckPagePopped);

    /// <summary>Pushing items and popping them returns the items in reverse order and notifies once per change.</summary>
    /// <returns>The asynchronous test.</returns>
    [Test]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Task StackHelpersPushAndPopInLastInFirstOutOrder() => Run(Gen.Int.Array[0, MaxStackSize], CheckPushAndPop);

    /// <summary>A reset push replaces whatever was on the stack with the single new item.</summary>
    /// <returns>The asynchronous test.</returns>
    [Test]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Task StackHelpersResetKeepsOnlyTheNewItem() => Run(Gen.Select(Gen.Int.Array[0, MaxStackSize], Gen.Int), CheckReset);

    /// <summary>Popping to the root keeps the first item and destroys every other destructible item from the top down.</summary>
    /// <returns>The asynchronous test.</returns>
    [Test]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Task StackHelpersPopRootKeepsTheFirstItemAndDestroysTheRest() => Run(Gen.Int[1, MaxStackSize], CheckPopRoot);

    /// <summary>Popping to the root of an empty stack, or of no stack, is refused and null stacks are rejected.</summary>
    /// <returns>The asynchronous test.</returns>
    [Test]
    public async Task StackHelpersRefuseEmptyAndMissingStacks()
    {
        using var empty = new BehaviorSubject<IImmutableList<int>>(ImmutableList<int>.Empty);
        await Assert.That(() => StackHarness.PopRoot(empty)).Throws<InvalidOperationException>();
        await Assert.That(static () => StackHarness.PopRoot<int>(null!)).Throws<InvalidOperationException>();
        await Assert.That(static () => StackHarness.Push(null!, 0, false)).Throws<ArgumentNullException>();
        await Assert.That(static () => StackHarness.Pop<int>(null!)).Throws<ArgumentNullException>();
    }

    /// <summary>A service refuses a missing view.</summary>
    /// <returns>The asynchronous test.</returns>
    [Test]
    public async Task ConstructorsRefuseAMissingView()
    {
        PageFactory factory = new();
        await Assert.That(() => new StackHarness(null!, factory)).Throws<ArgumentNullException>();
        await Assert.That(() => new ParameterViewStackServiceBase(null!, factory)).Throws<ArgumentNullException>();
    }

    /// <summary>Compares two lists element by element by reference or value equality.</summary>
    /// <typeparam name="T">The element type.</typeparam>
    /// <param name="actual">The observed list.</param>
    /// <param name="expected">The expected list.</param>
    /// <returns>True when both lists hold equal elements in the same order.</returns>
    private static bool Matches<T>(IReadOnlyList<T> actual, IReadOnlyList<T> expected)
    {
        if (actual.Count != expected.Count)
        {
            return false;
        }

        for (var index = 0; index < actual.Count; index++)
        {
            if (!EqualityComparer<T>.Default.Equals(actual[index], expected[index]))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>Runs a random operation sequence against a service and the list model.</summary>
    /// <param name="operations">The operations to run.</param>
    /// <returns>A task that completes after every operation was checked.</returns>
    private static async Task CheckRandomNavigation(Operation[] operations)
    {
        using var view = new NavigationViewMock();
        var factory = new PageFactory();
        using var service = new ViewStackService(view, factory, new Splat.WrappingFullLogger(new Splat.NullLogger()));
        NavigationModel model = new();
        foreach (var operation in operations)
        {
            Page page = new(model.IssueId());
            factory.Next = page;
            await Apply(service, page, model, operation);
            await model.AssertMatches(service);
        }

        await model.AssertDestroyCounts();
    }

    /// <summary>Runs one operation against the service and the list model.</summary>
    /// <param name="service">The service under test.</param>
    /// <param name="page">The page the operation may push.</param>
    /// <param name="model">The list model.</param>
    /// <param name="operation">The operation to run.</param>
    /// <returns>A task that completes after the operation.</returns>
    private static async Task Apply(ViewStackService service, Page page, NavigationModel model, Operation operation)
    {
        switch (operation)
        {
            case Operation.PushPage:
            {
                await service.PushPage(page);
                model.Pages.Add(page);
                break;
            }

            case Operation.PushPageReset:
            {
                await service.PushPage(page, Contract, true);
                model.Reset(page);
                break;
            }

            case Operation.PushModal:
            {
                await service.PushModal(page);
                model.Modals.Add(page);
                break;
            }

            case Operation.PushPageByType:
            {
                await service.PushPage(typeof(Page), null, false, false);
                model.Pages.Add(page);
                break;
            }

            case Operation.PushModalByType:
            {
                await service.PushModal(typeof(Page), Contract);
                model.Modals.Add(page);
                break;
            }

            case Operation.PushPageGeneric:
            {
                await service.PushPage<Page>(Contract, true, false);
                model.Reset(page);
                break;
            }

            case Operation.PushModalGeneric:
            {
                await service.PushModal<Page>();
                model.Modals.Add(page);
                break;
            }

            default:
            {
                await ApplyPop(service, model, operation);
                break;
            }
        }
    }

    /// <summary>Runs one pop operation, checking that popping an empty stack is refused.</summary>
    /// <param name="service">The service under test.</param>
    /// <param name="model">The list model.</param>
    /// <param name="operation">The pop operation to run.</param>
    /// <returns>A task that completes after the operation.</returns>
    private static async Task ApplyPop(ViewStackService service, NavigationModel model, Operation operation)
    {
        switch (operation)
        {
            case Operation.PopPage when model.Pages.Count == 0:
            {
                await Assert.That(() => service.PopPage()).Throws<ArgumentOutOfRangeException>();
                break;
            }

            case Operation.PopPage:
            {
                await service.PopPage();
                model.PopPage();
                break;
            }

            case Operation.PopModal when model.Modals.Count == 0:
            {
                await Assert.That(async () => await service.PopModal()).Throws<InvalidOperationException>();
                break;
            }

            case Operation.PopModal:
            {
                await service.PopModal();
                model.PopModal();
                break;
            }

            case Operation.PopToRoot when model.Pages.Count == 0:
            {
                await Assert.That(async () => await service.PopToRootPage()).Throws<InvalidOperationException>();
                break;
            }

            default:
            {
                await service.PopToRootPage();
                model.PopToRoot();
                break;
            }
        }
    }

    /// <summary>Pushes pages, then has the view report random pages as popped and compares the stack with the model.</summary>
    /// <param name="state">The number of pushed pages and the pages the view reports as popped.</param>
    /// <returns>A task that completes after every report was checked.</returns>
    private static async Task CheckPagePopped((int Size, int[] Picks) state)
    {
        using var view = new PoppingView();
        using var service = new ViewStackService(view, new PageFactory(), new Splat.WrappingFullLogger(new Splat.NullLogger()));
        List<Page> pages = [];
        for (var index = 0; index < state.Size; index++)
        {
            Page page = new(index);
            await service.PushPage(page);
            pages.Add(page);
        }

        Page stranger = new(-1);
        foreach (var pick in state.Picks)
        {
            var popped = pick < pages.Count ? pages[pick] : stranger;
            view.Pop(popped);
            if (pages.Count > 0 && ReferenceEquals(popped, pages[^1]))
            {
                pages.RemoveAt(pages.Count - 1);
            }

            await Assert.That(Matches(await service.PageStack.FirstAsync(), pages)).IsTrue();
        }
    }

    /// <summary>Pushes the items, pops them all and checks order and notifications.</summary>
    /// <param name="items">The items to push.</param>
    /// <returns>A task that completes after the assertions.</returns>
    private static async Task CheckPushAndPop(int[] items)
    {
        using var subject = new BehaviorSubject<IImmutableList<int>>(ImmutableList<int>.Empty);
        var ticks = 0;
        using var subscription = subject.Subscribe(_ => ticks++);
        foreach (var item in items)
        {
            StackHarness.Push(subject, item, false);
        }

        await Assert.That(Matches(subject.Value, items)).IsTrue();
        await Assert.That(ticks).IsEqualTo(items.Length + 1);

        for (var index = items.Length - 1; index >= 0; index--)
        {
            await Assert.That(StackHarness.Pop(subject)).IsEqualTo(items[index]);
        }

        await Assert.That(subject.Value.Count).IsEqualTo(0);
        await Assert.That(ticks).IsEqualTo((items.Length * NotificationsPerChange) + 1);
        await Assert.That(() => StackHarness.Pop(subject)).Throws<InvalidOperationException>();
    }

    /// <summary>Resets a stack with a new item and checks only that item remains.</summary>
    /// <param name="state">The initial stack and the item pushed with a reset.</param>
    /// <returns>A task that completes after the assertion.</returns>
    private static async Task CheckReset((int[] Items, int Item) state)
    {
        using var subject = new BehaviorSubject<IImmutableList<int>>(ImmutableList.CreateRange(state.Items));
        StackHarness.Push(subject, state.Item, true);
        await Assert.That(Matches(subject.Value, [state.Item])).IsTrue();
    }

    /// <summary>Pops a stack to its root and checks what is kept and the order of destruction.</summary>
    /// <param name="size">The number of items on the stack.</param>
    /// <returns>A task that completes after the assertions.</returns>
    private static async Task CheckPopRoot(int size)
    {
        List<int> destroyOrder = [];
        var builder = ImmutableList.CreateBuilder<OrderedPage>();
        List<int> expectedOrder = [];
        for (var id = 0; id < size; id++)
        {
            builder.Add(new(id, destroyOrder));
            if (id > 0)
            {
                expectedOrder.Insert(0, id);
            }
        }

        var items = builder.ToImmutable();
        using var subject = new BehaviorSubject<IImmutableList<OrderedPage>>(items);
        StackHarness.PopRoot(subject);
        await Assert.That(subject.Value.Count).IsEqualTo(1);
        await Assert.That(subject.Value[0]).IsSameReferenceAs(items[0]);
        await Assert.That(Matches(destroyOrder, expectedOrder)).IsTrue();
    }

    /// <summary>Runs a property and checks that at least one generated case was tested.</summary>
    /// <typeparam name="T">The generated case type.</typeparam>
    /// <param name="generator">The case generator.</param>
    /// <param name="check">The property to check for each case.</param>
    /// <returns>A task that completes after the property was checked.</returns>
    private async Task Run<T>(Gen<T> generator, Func<T, Task> check)
    {
        await generator.SampleAsync(state =>
        {
            _ = Interlocked.Increment(ref _runs);
            return check(state);
        });
        await Assert.That(Volatile.Read(ref _runs)).IsGreaterThan(0);
    }

    /// <summary>A list model of the page and modal stacks and the expected destroy counts.</summary>
    private sealed class NavigationModel
    {
        /// <summary>The destroy count of a page that was popped once.</summary>
        private const int DestroyedOnce = 1;

        /// <summary>The expected destroy count of each tracked page.</summary>
        private readonly Dictionary<Page, int> _expectedDestroys = [];

        /// <summary>The next page identifier.</summary>
        private int _nextId;

        /// <summary>Gets the expected page stack.</summary>
        public List<Page> Pages { get; } = [];

        /// <summary>Gets the expected modal stack.</summary>
        public List<Page> Modals { get; } = [];

        /// <summary>Takes the next page identifier.</summary>
        /// <returns>The identifier.</returns>
        public int IssueId() => _nextId++;

        /// <summary>Replaces the page stack with a single page.</summary>
        /// <param name="page">The page.</param>
        public void Reset(Page page)
        {
            Pages.Clear();
            Pages.Add(page);
        }

        /// <summary>Removes the top page and expects it to be destroyed once.</summary>
        public void PopPage()
        {
            _expectedDestroys[Pages[^1]] = DestroyedOnce;
            Pages.RemoveAt(Pages.Count - 1);
        }

        /// <summary>Removes the top modal and expects it to be destroyed once.</summary>
        public void PopModal()
        {
            _expectedDestroys[Modals[^1]] = DestroyedOnce;
            Modals.RemoveAt(Modals.Count - 1);
        }

        /// <summary>Removes every page above the root.</summary>
        /// <remarks>
        /// The mock view reports each popped page itself, so the service has already dropped them before it would
        /// destroy them. Destruction of those pages is therefore not asserted.
        /// </remarks>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void PopToRoot() => Pages.RemoveRange(1, Pages.Count - 1);

        /// <summary>Checks the observed stacks and top items equal the model.</summary>
        /// <param name="service">The service under test.</param>
        /// <returns>A task that completes after the assertions.</returns>
        public async Task AssertMatches(ViewStackService service)
        {
            await Assert.That(Matches(await service.PageStack.FirstAsync(), Pages)).IsTrue();
            await Assert.That(Matches(await service.ModalStack.FirstAsync(), Modals)).IsTrue();
            if (Pages.Count > 0)
            {
                await Assert.That(await service.TopPage()).IsSameReferenceAs(Pages[^1]);
            }

            if (Modals.Count > 0)
            {
                await Assert.That(await service.TopModal()).IsSameReferenceAs(Modals[^1]);
            }
        }

        /// <summary>Checks every tracked page was destroyed the expected number of times.</summary>
        /// <returns>A task that completes after the assertions.</returns>
        public async Task AssertDestroyCounts()
        {
            foreach (var (page, count) in _expectedDestroys)
            {
                await Assert.That(page.Destroyed).IsEqualTo(count);
            }
        }
    }

    /// <summary>A destructible view model that counts how often it was destroyed.</summary>
    /// <param name="id">The identifier of the page.</param>
    [System.Diagnostics.DebuggerDisplay("Page: {Id}")]
    private sealed class Page(int id) : IViewModel, IDestructible
    {
        /// <summary>Gets the number of times the page was destroyed.</summary>
        public int Destroyed { get; private set; }

        /// <inheritdoc/>
        public string? Id { get; } = id.ToString(CultureInfo.InvariantCulture);

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void Destroy() => Destroyed++;
    }

    /// <summary>A destructible view model that records the order it was destroyed in.</summary>
    /// <param name="id">The identifier of the page.</param>
    /// <param name="destroyOrder">The shared destroy record.</param>
    [System.Diagnostics.DebuggerDisplay("OrderedPage: {Id}")]
    private sealed class OrderedPage(int id, List<int> destroyOrder) : IViewModel, IDestructible
    {
        /// <inheritdoc/>
        public string? Id { get; } = id.ToString(CultureInfo.InvariantCulture);

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void Destroy() => destroyOrder.Add(id);
    }

    /// <summary>Returns the page the test queued for the next navigation.</summary>
    private sealed class PageFactory : IViewModelFactory
    {
        /// <summary>Gets or sets the page returned by the next call.</summary>
        public Page? Next { get; set; }

        /// <inheritdoc/>
        public IViewModel Create(Type viewModelType, string? contract) => Next ?? throw new InvalidOperationException("No page was queued.");
    }

    /// <summary>A view whose page pops are driven directly by the test.</summary>
    private sealed class PoppingView : IView, IDisposable
    {
        /// <summary>Signals popped pages.</summary>
        private readonly Subject<IViewModel?> _popped = new();

        /// <inheritdoc/>
        public IScheduler MainThreadScheduler => CurrentThreadScheduler.Instance;

        /// <inheritdoc/>
        public IObservable<IViewModel?> PagePopped => _popped;

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public IObservable<Unit> PopModal() => Observable.Return(Unit.Default);

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public IObservable<Unit> PopPage(bool animate) => Observable.Return(Unit.Default);

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public IObservable<Unit> PopToRootPage(bool animate) => PopPage(animate);

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public IObservable<Unit> PushModal(IViewModel modalViewModel, string? contract, bool withNavigationPage) => PopModal();

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public IObservable<Unit> PushPage(IViewModel viewModel, string? contract, bool resetStack, bool animate) => PopPage(animate);

        /// <summary>Reports a page as popped.</summary>
        /// <param name="page">The popped page.</param>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void Pop(IViewModel page) => _popped.OnNext(page);

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void Dispose() => _popped.Dispose();
    }

    /// <summary>A view stack service that exposes the protected stack helpers.</summary>
    /// <param name="view">The navigation view.</param>
    /// <param name="factory">The view model factory.</param>
    private sealed class StackHarness(IView view, IViewModelFactory factory) : ViewStackServiceBase(view, factory)
    {
        /// <summary>Adds an item to a stack subject.</summary>
        /// <typeparam name="T">The item type.</typeparam>
        /// <param name="subject">The stack subject.</param>
        /// <param name="item">The item.</param>
        /// <param name="reset">Whether to replace the stack.</param>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void Push<T>(BehaviorSubject<IImmutableList<T>> subject, T item, bool reset) => AddToStackAndTick(subject, item, reset);

        /// <summary>Pops an item from a stack subject.</summary>
        /// <typeparam name="T">The item type.</typeparam>
        /// <param name="subject">The stack subject.</param>
        /// <returns>The popped item.</returns>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static T Pop<T>(BehaviorSubject<IImmutableList<T>> subject) => PopStackAndTick(subject);

        /// <summary>Pops a stack subject down to its first item.</summary>
        /// <typeparam name="T">The item type.</typeparam>
        /// <param name="subject">The stack subject.</param>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void PopRoot<T>(BehaviorSubject<IImmutableList<T>> subject) => PopRootAndTick(subject);
    }
}
