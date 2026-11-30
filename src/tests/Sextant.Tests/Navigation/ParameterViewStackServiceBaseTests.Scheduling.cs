// Copyright (c) ReactiveUI and Contributors. All rights reserved.
// ReactiveUI and Contributors licenses this file to you under the MIT license.
// See the LICENSE file in the project root for full license information.

using System.Reactive;
using System.Reactive.Concurrency;
using System.Reactive.Linq;
using System.Runtime.CompilerServices;
using CsCheck;
using Sextant.Mocks;

namespace Sextant.Tests;

/// <summary>Checks <see cref="ParameterViewStackServiceBase"/> scheduling order, cancellation, hostile callbacks and argument checks.</summary>
public sealed partial class ParameterViewStackServiceBaseTests
{
    /// <summary>The kind of the stack change entry.</summary>
    private const string StackChanged = "stack";

    /// <summary>The most queued actions that run before a push is disposed.</summary>
    private const int MaxQueuedActions = 8;

    /// <summary>The calls that must refuse a null view model or a null parameter.</summary>
    private static readonly Func<ParameterViewStackService, ScriptedPage, IObservable<Unit>>[] NullArgumentCalls =
    [
        static (service, _) => service.PushPage((INavigable)null!, new NavigationParameter()),
        static (service, _) => service.PushPage((INavigable)null!, new NavigationParameter(), null, true, false),
        static (service, page) => service.PushPage(page, null!),
        static (service, page) => service.PushPage(page, null!, null, true, false),
        static (service, _) => service.PushPage(typeof(ScriptedPage), null!),
        static (service, _) => service.PushPage<ScriptedPage>(null!),
        static (service, _) => service.PushModal((INavigable)null!, new NavigationParameter()),
        static (service, _) => service.PushModal((INavigable)null!, new NavigationParameter(), null, false),
        static (service, page) => service.PushModal(page, null!),
        static (service, _) => service.PushModal(typeof(ScriptedPage), null!),
        static (service, _) => service.PushModal<ScriptedPage>(null!),
        static (service, _) => service.PopPage(null!),
        static (service, _) => service.PopPage(null!, false),
    ];

    /// <summary>The calls that create a view model of the wrong type.</summary>
    private static readonly Func<ParameterViewStackService, IObservable<Unit>>[] WrongTypeCalls =
    [
        static service => service.PushPage(typeof(ScriptedPage), new NavigationParameter()),
        static service => service.PushPage<ScriptedPage>(new NavigationParameter()),
        static service => service.PushModal(typeof(ScriptedPage), new NavigationParameter()),
        static service => service.PushModal<ScriptedPage>(new NavigationParameter()),
    ];

    /// <summary>The ways a lifecycle callback can behave.</summary>
    private enum ScriptBehavior
    {
        /// <summary>Emits one value and completes.</summary>
        Single = 0,

        /// <summary>Fails with an error.</summary>
        Throw = 1,

        /// <summary>Never emits or completes.</summary>
        Never = 2,

        /// <summary>Emits several values and completes.</summary>
        Many = 3,
    }

    /// <summary>A push does nothing until the main thread queue runs, then runs its callbacks in order with the same parameter.</summary>
    /// <returns>The asynchronous test.</returns>
    [Test]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Task QueuedPushesWaitForTheMainThreadAndKeepTheirOrder() =>
        RunProperty(Gen.Select(Gen.Bool, Gen.Bool, Gen.Bool), CheckQueuedPush);

    /// <summary>Disposing a push at any point stops every later stack change and callback.</summary>
    /// <returns>The asynchronous test.</returns>
    [Test]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Task DisposedPushesStopChangingState() =>
        RunProperty(Gen.Select(Gen.Bool, Gen.Int[0, MaxQueuedActions]), CheckDisposedPush);

    /// <summary>Lifecycle callbacks that fail, never finish or emit many values do not break navigation.</summary>
    /// <returns>The asynchronous test.</returns>
    [Test]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Task HostileCallbacksDoNotBreakNavigation() =>
        RunProperty(
            Gen.Select(
                Gen.Bool,
                Gen.Enum<ScriptBehavior>(),
                Gen.Enum<ScriptBehavior>(),
                Gen.Enum<ScriptBehavior>(),
                static (modal, navigating, navigated, from) => new Hostile(modal, navigating, navigated, from)),
            CheckHostileCallbacks);

    /// <summary>A null view model or parameter is refused by every overload and changes nothing.</summary>
    /// <returns>The asynchronous test.</returns>
    [Test]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Task NullArgumentsAreRefused() =>
        RunProperty(Gen.Int[0, NullArgumentCalls.Length - 1], CheckNullArgument);

    /// <summary>A factory result that is not navigable fails with an invalid cast and changes nothing.</summary>
    /// <returns>The asynchronous test.</returns>
    [Test]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Task NonNavigableFactoryResultsAreRefused() =>
        RunProperty(Gen.Int[0, WrongTypeCalls.Length - 1], CheckWrongType);

    /// <summary>Pushes through a queue scheduler and checks nothing happens before the queue runs.</summary>
    /// <param name="input">Whether to push a modal, reset the stack and animate.</param>
    /// <returns>A task that completes after the assertions.</returns>
    private static async Task CheckQueuedPush((bool Modal, bool Reset, bool Animate) input)
    {
        QueueScheduler queue = new();
        using var view = new NavigationViewMock(queue);
        using var service = new ParameterViewStackService(view, new ViewModelFactoryMock(), new Splat.WrappingFullLogger(new Splat.NullLogger()));
        List<ScriptEntry> log = [];
        ScriptedPage page = new(log);
        NavigationParameter parameter = [];
        using var pages = service.PageStack.Skip(1).Subscribe(_ => log.Add(new(StackChanged, null)));
        using var modals = service.ModalStack.Skip(1).Subscribe(_ => log.Add(new(StackChanged, null)));
        var completed = false;
        var push = input.Modal ? service.PushModal(page, parameter, null, input.Animate) : service.PushPage(page, parameter, null, input.Reset, input.Animate);
        var values = 0;
        using var subscription = push.Subscribe(_ => values++, () => completed = true);
        await Assert.That(log.Count).IsEqualTo(0);
        await Assert.That(completed).IsFalse();
        queue.Drain();
        await Assert.That(completed).IsTrue();
        await Assert.That(values).IsEqualTo(1);
        ScriptEntry[] expected = [new(ScriptedPage.NavigatingKind, parameter), new(StackChanged, null), new(ScriptedPage.NavigatedKind, parameter)];
        await Assert.That(log.Count).IsEqualTo(expected.Length);
        for (var index = 0; index < expected.Length; index++)
        {
            await Assert.That(log[index]).IsEqualTo(expected[index]);
        }
    }

    /// <summary>Pushes through a queue scheduler, disposes after part of the queue ran and checks no later change happens.</summary>
    /// <param name="input">Whether to push a modal and how many queued actions run before disposal.</param>
    /// <returns>A task that completes after the assertions.</returns>
    private static async Task CheckDisposedPush((bool Modal, int RunBefore) input)
    {
        QueueScheduler queue = new();
        using var view = new NavigationViewMock(queue);
        using var service = new ParameterViewStackService(view, new ViewModelFactoryMock(), new Splat.WrappingFullLogger(new Splat.NullLogger()));
        List<ScriptEntry> log = [];
        ScriptedPage page = new(log);
        NavigationParameter parameter = [];
        using var pages = service.PageStack.Skip(1).Subscribe(_ => log.Add(new(StackChanged, null)));
        using var modals = service.ModalStack.Skip(1).Subscribe(_ => log.Add(new(StackChanged, null)));
        var subscription = (input.Modal ? service.PushModal(page, parameter) : service.PushPage(page, parameter)).Subscribe();
        queue.Run(input.RunBefore);
        subscription.Dispose();
        var disposedAt = log.Count;
        queue.Drain();

        // Disposal reaches the subscription through the main thread queue, so work queued before it may still finish, in order and without repeats.
        ScriptEntry[] full = [new(ScriptedPage.NavigatingKind, parameter), new(StackChanged, null), new(ScriptedPage.NavigatedKind, parameter)];
        await Assert.That(log.Count).IsLessThanOrEqualTo(full.Length);
        for (var index = 0; index < log.Count; index++)
        {
            await Assert.That(log[index]).IsEqualTo(full[index]);
        }

        var drained = log.Count;
        queue.Drain();
        await Assert.That(log.Count).IsEqualTo(drained);
        if (input.RunBefore != 0)
        {
            return;
        }

        await Assert.That(disposedAt).IsEqualTo(0);
        await Assert.That(drained).IsEqualTo(0);
    }

    /// <summary>Pushes and pops a page whose callbacks misbehave and checks the stacks still follow the model.</summary>
    /// <param name="hostile">The callback behaviors to use.</param>
    /// <returns>A task that completes after the assertions.</returns>
    private static async Task CheckHostileCallbacks(Hostile hostile)
    {
        using var view = new NavigationViewMock();
        using var service = new ParameterViewStackService(view, new ViewModelFactoryMock(), new Splat.WrappingFullLogger(new Splat.NullLogger()));
        List<ScriptEntry> log = [];
        ScriptedPage page = new(log, hostile.Navigating, hostile.Navigated, hostile.From);
        NavigationParameter parameter = [];
        await (hostile.Modal ? service.PushModal(page, parameter) : service.PushPage(page, parameter));
        var stack = await (hostile.Modal ? service.ModalStack : service.PageStack).FirstAsync();
        await Assert.That(stack.Count).IsEqualTo(1);
        await Assert.That(stack[0]).IsSameReferenceAs(page);
        if (hostile.Modal)
        {
            return;
        }

        await service.PopPage(parameter);
        await Assert.That((await service.PageStack.FirstAsync()).Count).IsEqualTo(0);
    }

    /// <summary>Calls an overload with a null argument.</summary>
    /// <param name="index">The overload to call.</param>
    /// <returns>A task that completes after the assertions.</returns>
    private static async Task CheckNullArgument(int index)
    {
        using var view = new NavigationViewMock();
        ScriptedPage page = new([]);
        using var service = new ParameterViewStackService(view, new ViewModelFactoryMock(page), new Splat.WrappingFullLogger(new Splat.NullLogger()));
        await Assert.That(() => NullArgumentCalls[index](service, page)).Throws<ArgumentNullException>();
        await Assert.That((await service.PageStack.FirstAsync()).Count).IsEqualTo(0);
        await Assert.That((await service.ModalStack.FirstAsync()).Count).IsEqualTo(0);
    }

    /// <summary>Calls an overload whose factory returns a view model that is not navigable.</summary>
    /// <param name="index">The overload to call.</param>
    /// <returns>A task that completes after the assertions.</returns>
    private static async Task CheckWrongType(int index)
    {
        using var view = new NavigationViewMock();
        using var service = new ParameterViewStackService(view, new ViewModelFactoryMock(new PlainPage()), new Splat.WrappingFullLogger(new Splat.NullLogger()));
        await Assert.That(() => WrongTypeCalls[index](service)).Throws<InvalidCastException>();
        await Assert.That((await service.PageStack.FirstAsync()).Count).IsEqualTo(0);
        await Assert.That((await service.ModalStack.FirstAsync()).Count).IsEqualTo(0);
    }

    /// <summary>The behaviors a hostile page uses.</summary>
    /// <param name="Modal">Whether the page is pushed as a modal.</param>
    /// <param name="Navigating">The behavior of <c>WhenNavigatingTo</c>.</param>
    /// <param name="Navigated">The behavior of <c>WhenNavigatedTo</c>.</param>
    /// <param name="From">The behavior of <c>WhenNavigatedFrom</c>.</param>
    private readonly record struct Hostile(bool Modal, ScriptBehavior Navigating, ScriptBehavior Navigated, ScriptBehavior From);

    /// <summary>A callback or stack change and the parameter involved.</summary>
    /// <param name="Kind">The callback name or the stack change marker.</param>
    /// <param name="Parameter">The parameter passed to the callback, or null.</param>
    private readonly record struct ScriptEntry(string Kind, INavigationParameter? Parameter);

    /// <summary>A scheduler that queues work until the test runs it, ignoring due times.</summary>
    private sealed class QueueScheduler : IScheduler
    {
        /// <summary>The work waiting to run.</summary>
        private readonly Queue<QueuedAction> _queue = new();

        /// <inheritdoc/>
        public DateTimeOffset Now => DateTimeOffset.UnixEpoch;

        /// <inheritdoc/>
        public IDisposable Schedule<TState>(TState state, Func<IScheduler, TState, IDisposable> action)
        {
            QueuedAction queued = new(() => action(this, state));
            _queue.Enqueue(queued);
            return queued;
        }

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public IDisposable Schedule<TState>(TState state, TimeSpan dueTime, Func<IScheduler, TState, IDisposable> action) => Schedule(state, action);

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public IDisposable Schedule<TState>(TState state, DateTimeOffset dueTime, Func<IScheduler, TState, IDisposable> action) => Schedule(state, action);

        /// <summary>Runs up to a number of queued actions.</summary>
        /// <param name="count">The most actions to run.</param>
        public void Run(int count)
        {
            var run = 0;
            while (run < count && RunNext())
            {
                run++;
            }
        }

        /// <summary>Runs queued actions until the queue is empty.</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void Drain() => Run(int.MaxValue);

        /// <summary>Runs the oldest queued action.</summary>
        /// <returns>True when an action ran, false when the queue was empty.</returns>
        private bool RunNext()
        {
            if (!_queue.TryDequeue(out var next))
            {
                return false;
            }

            next.Run();
            return true;
        }
    }

    /// <summary>One queued action that can be cancelled.</summary>
    /// <param name="work">The work to run.</param>
    private sealed class QueuedAction(Func<IDisposable> work) : IDisposable
    {
        /// <summary>The disposable the work returned.</summary>
        private IDisposable? _result;

        /// <summary>Whether the action was cancelled.</summary>
        private bool _cancelled;

        /// <summary>Runs the work unless it was cancelled.</summary>
        public void Run()
        {
            if (!_cancelled)
            {
                _result = work();
            }
        }

        /// <inheritdoc/>
        public void Dispose()
        {
            _cancelled = true;
            _result?.Dispose();
        }
    }

    /// <summary>A navigable page whose callbacks record into a shared log and behave as scripted.</summary>
    /// <param name="log">The log shared with the test.</param>
    /// <param name="navigating">The behavior of <c>WhenNavigatingTo</c>.</param>
    /// <param name="navigated">The behavior of <c>WhenNavigatedTo</c>.</param>
    /// <param name="from">The behavior of <c>WhenNavigatedFrom</c>.</param>
    private sealed class ScriptedPage(
        List<ScriptEntry> log,
        ScriptBehavior navigating = ScriptBehavior.Single,
        ScriptBehavior navigated = ScriptBehavior.Single,
        ScriptBehavior from = ScriptBehavior.Single) : INavigable
    {
        /// <summary>The kind of the navigating callback entry.</summary>
        public const string NavigatingKind = "navigating";

        /// <summary>The kind of the navigated callback entry.</summary>
        public const string NavigatedKind = "navigated";

        /// <summary>The number of values the many behavior emits.</summary>
        private const int ManyCount = 3;

        /// <inheritdoc/>
        public string? Id => null;

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public IObservable<Unit> WhenNavigatingTo(INavigationParameter parameter) => Script(NavigatingKind, navigating, parameter);

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public IObservable<Unit> WhenNavigatedTo(INavigationParameter parameter) => Script(NavigatedKind, navigated, parameter);

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public IObservable<Unit> WhenNavigatedFrom(INavigationParameter parameter) => Script("from", from, parameter);

        /// <summary>Records a callback and returns the scripted observable.</summary>
        /// <param name="kind">The callback name.</param>
        /// <param name="behavior">How the observable behaves.</param>
        /// <param name="parameter">The parameter passed to the callback.</param>
        /// <returns>The scripted observable.</returns>
        private IObservable<Unit> Script(string kind, ScriptBehavior behavior, INavigationParameter parameter)
        {
            log.Add(new(kind, parameter));
            return behavior switch
            {
                ScriptBehavior.Throw => Observable.Throw<Unit>(new InvalidOperationException("The callback failed.")),
                ScriptBehavior.Never => Observable.Never<Unit>(),
                ScriptBehavior.Many => Observable.Range(0, ManyCount).Select(static _ => Unit.Default),
                _ => Observable.Return(Unit.Default),
            };
        }
    }
}
