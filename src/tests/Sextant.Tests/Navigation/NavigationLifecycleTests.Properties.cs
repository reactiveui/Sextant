// Copyright (c) ReactiveUI and Contributors. All rights reserved.
// ReactiveUI and Contributors licenses this file to you under the MIT license.
// See the LICENSE file in the project root for full license information.

using System.Reactive.Concurrency;
using System.Reactive.Disposables;
using System.Reactive.Linq;
using System.Reactive.Subjects;
using System.Runtime.CompilerServices;
using CsCheck;
using Microsoft.Maui.Controls;
using Microsoft.Maui.Controls.Internals;
using Sextant.Maui;
using Sextant.Mocks;

namespace Sextant.Tests.Navigation;

/// <summary>Checks the MAUI navigation helpers against list models with random stacks, binding contexts and event sequences.</summary>
public sealed partial class NavigationLifecycleTests
{
    /// <summary>The largest starting stack size.</summary>
    private const int MaxStackSize = 10;

    /// <summary>The most items in a random sequence.</summary>
    private const int MaxSequence = 30;

    /// <summary>The number of binding context kinds a popped page can have.</summary>
    private const int ContextKinds = 5;

    /// <summary>The binding context kind for a plain object.</summary>
    private const int PlainKind = 1;

    /// <summary>The binding context kind that only implements the navigated interface.</summary>
    private const int NavigatedKind = 2;

    /// <summary>The binding context kind that only implements the destructible interface.</summary>
    private const int DestructibleKind = 3;

    /// <summary>The binding context kind that implements both interfaces.</summary>
    private const int BothKind = 4;

    /// <summary>The binding context kind that stands for a missing current page.</summary>
    private const int NoPage = ContextKinds;

    /// <summary>The number of generated cases the current test checked.</summary>
    private int _runs;

    /// <summary>A push keeps old pages unless it resets the stack, and a reset leaves exactly the new page.</summary>
    /// <returns>The asynchronous test.</returns>
    [Test]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Task PushPageMatchesAListModel() =>
        RunProperty(Gen.Select(Gen.Int[0, MaxStackSize], Gen.Bool, Gen.Bool), CheckPushPage);

    /// <summary>A device pop notifies only the models that implement the matching lifecycle interface, once each.</summary>
    /// <returns>The asynchronous test.</returns>
    [Test]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Task PagePoppedNotifiesMatchingModelsOnce() =>
        RunProperty(Gen.Select(Gen.Int[0, ContextKinds - 1], Gen.Int[0, NoPage]), CheckPagePopped);

    /// <summary>Pop events publish exactly the view models, in order, and disposing removes the handler.</summary>
    /// <returns>The asynchronous test.</returns>
    [Test]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Task ViewModelPopsEqualTheFilteredInput() =>
        RunProperty(Gen.Int[0, 2].Array[0, MaxSequence], CheckViewModelPops);

    /// <summary>Lifecycle runs for exactly the pops whose latest navigation source is the device.</summary>
    /// <returns>The asynchronous test.</returns>
    [Test]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Task DevicePopsFollowTheLatestSource() =>
        RunProperty(Gen.Select(Gen.Bool, Gen.Bool).Array[0, MaxSequence], CheckDevicePops);

    /// <summary>A behavior mirrors the binding context until it is detached, and can be disposed again.</summary>
    /// <returns>The asynchronous test.</returns>
    [Test]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Task BehaviorMirrorsBindingContextUntilDetached() =>
        RunProperty(Gen.Select(Gen.Bool.Array[0, MaxSequence], Gen.Bool.Array[0, MaxSequence]), CheckBehavior);

    /// <summary>Pushes onto a list-backed stack and checks the result against the model.</summary>
    /// <param name="input">The starting stack size, whether to reset and whether to animate.</param>
    /// <returns>A task that completes after the assertions.</returns>
    private static async Task CheckPushPage((int Existing, bool Reset, bool Animate) input)
    {
        List<Page> pages = [];
        for (var index = 0; index < input.Existing; index++)
        {
            pages.Add(new ContentPage());
        }

        List<Page> before = [.. pages];
        ListNavigation navigation = new(pages);
        ContentPage page = new();
        await NavigationOperations.PushPage(navigation, page, input.Reset, input.Animate);
        if (!input.Reset)
        {
            before.Add(page);
            await AssertSameStack(pages, before);
            await Assert.That(navigation.Animations.Count).IsEqualTo(1);
            await Assert.That(navigation.Animations[0]).IsEqualTo(input.Animate);
            return;
        }

        await AssertSameStack(pages, [page]);
        foreach (var old in before)
        {
            await Assert.That(pages.Contains(old)).IsFalse();
        }

        // A reset only pushes when there is nothing to replace, and never animates then.
        await Assert.That(navigation.Animations.Count).IsEqualTo(input.Existing == 0 ? 1 : 0);
        await Assert.That(navigation.Animations.TrueForAll(static animated => !animated)).IsTrue();
    }

    /// <summary>Raises a device pop for random binding contexts and checks each callback count.</summary>
    /// <param name="input">The kind of the popped page context and of the current page context.</param>
    /// <returns>A task that completes after the assertions.</returns>
    private static async Task CheckPagePopped((int Popped, int Current) input)
    {
        var popped = CreateContext(input.Popped);
        var current = CreateContext(input.Current);
        var currentPage = current is null && input.Current == NoPage ? null : new ContentPage { BindingContext = current };
        using var subscriptions = new CompositeDisposable();
        NavigationLifecycle.OnPagePopped(new ContentPage { BindingContext = popped }, currentPage, subscriptions);
        var (poppedArrivals, poppedDepartures, poppedDestructions) = Count(popped);
        var (currentArrivals, currentDepartures, currentDestructions) = Count(current);
        var poppedNavigates = Flag(input.Popped is NavigatedKind or BothKind);
        var currentNavigates = Flag(input.Current is NavigatedKind or BothKind);
        await Assert.That(poppedArrivals).IsEqualTo(0);
        await Assert.That(poppedDepartures).IsEqualTo(poppedNavigates);
        await Assert.That(poppedDestructions).IsEqualTo(Flag(input.Popped is DestructibleKind or BothKind));
        await Assert.That(currentArrivals).IsEqualTo(currentNavigates);
        await Assert.That(currentDepartures).IsEqualTo(0);
        await Assert.That(currentDestructions).IsEqualTo(0);
        await Assert.That(subscriptions.Count).IsEqualTo(poppedNavigates + currentNavigates);
    }

    /// <summary>Converts a condition to a count of one or zero.</summary>
    /// <param name="condition">The condition.</param>
    /// <returns>One when the condition holds, otherwise zero.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int Flag(bool condition) => condition ? 1 : 0;

    /// <summary>Creates the binding context for a pop event kind.</summary>
    /// <param name="kind">Zero for none, one for a plain object, otherwise a view model.</param>
    /// <returns>The context.</returns>
    private static object? CreatePopContext(int kind) => kind switch
    {
        0 => null,
        1 => new object(),
        _ => new TestModel(),
    };

    /// <summary>Raises pops with random binding contexts and compares the published view models with the filtered input.</summary>
    /// <param name="kinds">The binding context kind of each popped page.</param>
    /// <returns>A task that completes after the assertions.</returns>
    private static async Task CheckViewModelPops(int[] kinds)
    {
        EventHandler<NavigationEventArgs>? handler = null;
        var added = 0;
        var removed = 0;
        List<IViewModel> published = [];
        List<IViewModel> expected = [];
        using (var subscription = NavigationEvents.ObserveViewModelPops(
            x =>
            {
                added++;
                handler += x;
            },
            x =>
            {
                removed++;
                handler -= x;
            }).Subscribe(published.Add))
        {
            foreach (var kind in kinds)
            {
                var context = CreatePopContext(kind);
                if (context is TestModel model)
                {
                    expected.Add(model);
                }

                handler?.Invoke(subscription, new(new ContentPage { BindingContext = context }));
            }
        }

        await AssertSameModels(published, expected);
        await Assert.That(handler).IsNull();
        await Assert.That(added).IsEqualTo(1);
        await Assert.That(removed).IsEqualTo(added);
    }

    /// <summary>Interleaves source changes and pops and checks which pops ran lifecycle callbacks.</summary>
    /// <param name="events">Each event is a source change or a pop, and a device flag for source changes.</param>
    /// <returns>A task that completes after the assertions.</returns>
    private static async Task CheckDevicePops((bool IsSourceChange, bool Device)[] events)
    {
        LifecycleModel current = new();
        using var navigation = new NavigationView(ImmediateScheduler.Instance, new PlatformViewLocator(), new ContentPage { BindingContext = current });
        using var popped = new Subject<NavigationEventArgs>();
        using var source = new Subject<NavigationSource>();
        using var subscriptions = new CompositeDisposable();
        NavigationEvents.SubscribeDevicePops(navigation, popped, source, subscriptions);
        List<(LifecycleModel Model, bool Notified)> pops = [];
        bool? latestIsDevice = null;
        foreach (var (isSourceChange, device) in events)
        {
            if (isSourceChange)
            {
                latestIsDevice = device;
                source.OnNext(device ? NavigationSource.Device : NavigationSource.NavigationService);
                continue;
            }

            LifecycleModel model = new();
            pops.Add((model, latestIsDevice == true));
            popped.OnNext(new(new ContentPage { BindingContext = model }));
        }

        var notifiedCount = 0;
        foreach (var (_, notified) in pops)
        {
            notifiedCount += Flag(notified);
        }

        await Assert.That(current.Arrivals).IsEqualTo(notifiedCount);
        foreach (var (model, notified) in pops)
        {
            await Assert.That(model.Departures).IsEqualTo(notified ? 1 : 0);
            await Assert.That(model.Destructions).IsEqualTo(notified ? 1 : 0);
            await Assert.That(model.Arrivals).IsEqualTo(0);
        }
    }

    /// <summary>Changes the binding context while attached and detached and checks what the behavior mirrors.</summary>
    /// <param name="input">Whether each change before and after detaching sets an object or null.</param>
    /// <returns>A task that completes after the assertions.</returns>
    private static async Task CheckBehavior((bool[] Attached, bool[] Detached) input)
    {
        ContentPage page = new();
        ContextBehavior behavior = new();
        page.Behaviors.Add(behavior);
        foreach (var hasContext in input.Attached)
        {
            page.BindingContext = hasContext ? new object() : null;
            await Assert.That(behavior.BindingContext).IsSameReferenceAs(page.BindingContext);
        }

        var mirrored = behavior.BindingContext;
        _ = page.Behaviors.Remove(behavior);
        foreach (var hasContext in input.Detached)
        {
            page.BindingContext = hasContext ? new object() : null;
            await Assert.That(behavior.BindingContext).IsSameReferenceAs(mirrored);
        }

        behavior.Dispose();
        await Assert.That(() => behavior.Dispose()).ThrowsNothing();
    }

    /// <summary>Checks a stack holds the expected pages in order.</summary>
    /// <param name="actual">The observed stack.</param>
    /// <param name="expected">The expected stack.</param>
    /// <returns>A task that completes after the assertions.</returns>
    private static async Task AssertSameStack(List<Page> actual, List<Page> expected)
    {
        await Assert.That(actual.Count).IsEqualTo(expected.Count);
        for (var index = 0; index < expected.Count; index++)
        {
            await Assert.That(actual[index]).IsSameReferenceAs(expected[index]);
        }
    }

    /// <summary>Checks a list holds the expected view models in order.</summary>
    /// <param name="actual">The observed view models.</param>
    /// <param name="expected">The expected view models.</param>
    /// <returns>A task that completes after the assertions.</returns>
    private static async Task AssertSameModels(List<IViewModel> actual, List<IViewModel> expected)
    {
        await Assert.That(actual.Count).IsEqualTo(expected.Count);
        for (var index = 0; index < expected.Count; index++)
        {
            await Assert.That(actual[index]).IsSameReferenceAs(expected[index]);
        }
    }

    /// <summary>Creates a binding context of a kind.</summary>
    /// <param name="kind">The kind: none, plain, navigated only, destructible only or both.</param>
    /// <returns>The context.</returns>
    private static object? CreateContext(int kind) => kind switch
    {
        PlainKind => new object(),
        NavigatedKind => new NavigatedOnlyModel(),
        DestructibleKind => new DestructibleOnlyModel(),
        BothKind => new LifecycleModel(),
        _ => null,
    };

    /// <summary>Reads the lifecycle counts of a context.</summary>
    /// <param name="context">The context to read.</param>
    /// <returns>The arrivals, departures and destructions it recorded.</returns>
    private static (int Arrivals, int Departures, int Destructions) Count(object? context) => context switch
    {
        LifecycleModel both => (both.Arrivals, both.Departures, both.Destructions),
        NavigatedOnlyModel navigated => (navigated.Arrivals, navigated.Departures, 0),
        DestructibleOnlyModel destructible => (0, 0, destructible.Destructions),
        _ => (0, 0, 0),
    };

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

    /// <summary>A list-backed navigation stack that records push animation flags.</summary>
    /// <param name="pages">The pages in the stack.</param>
    private sealed class ListNavigation(List<Page> pages) : NavigationProxy
    {
        /// <summary>Gets the animation flag of each push.</summary>
        internal List<bool> Animations { get; } = [];

        /// <inheritdoc />
        protected override IReadOnlyList<Page> GetNavigationStack() => pages;

        /// <inheritdoc />
        protected override Task OnPushAsync(Page page, bool animated)
        {
            Animations.Add(animated);
            pages.Add(page);
            return Task.CompletedTask;
        }

        /// <inheritdoc />
        protected override Task OnPopToRootAsync(bool animated)
        {
            pages.RemoveRange(1, pages.Count - 1);
            return Task.CompletedTask;
        }

        /// <inheritdoc />
        protected override void OnInsertPageBefore(Page page, Page before) => pages.Insert(pages.IndexOf(before), page);

        /// <inheritdoc />
        protected override void OnRemovePage(Page page) => pages.Remove(page);
    }

    /// <summary>Records arrivals and departures only.</summary>
    private sealed class NavigatedOnlyModel : INavigated
    {
        /// <summary>Gets the number of arrivals.</summary>
        public int Arrivals { get; private set; }

        /// <summary>Gets the number of departures.</summary>
        public int Departures { get; private set; }

        /// <inheritdoc />
        public IObservable<System.Reactive.Unit> WhenNavigatedTo(INavigationParameter parameter)
        {
            Arrivals++;
            return Observable.Return(System.Reactive.Unit.Default);
        }

        /// <inheritdoc />
        public IObservable<System.Reactive.Unit> WhenNavigatedFrom(INavigationParameter parameter)
        {
            Departures++;
            return Observable.Return(System.Reactive.Unit.Default);
        }
    }

    /// <summary>Records destruction only.</summary>
    private sealed class DestructibleOnlyModel : IDestructible
    {
        /// <summary>Gets the number of destruction calls.</summary>
        public int Destructions { get; private set; }

        /// <inheritdoc />
        public void Destroy() => Destructions++;
    }
}
