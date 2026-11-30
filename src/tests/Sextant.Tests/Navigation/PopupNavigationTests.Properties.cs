// Copyright (c) ReactiveUI and Contributors. All rights reserved.
// ReactiveUI and Contributors licenses this file to you under the MIT license.
// See the LICENSE file in the project root for full license information.

using System.Collections.Immutable;
using System.Reactive;
using System.Reactive.Linq;
using System.Runtime.CompilerServices;
using CsCheck;
using Mopups.Interfaces;
using Sextant.Mocks;
using Sextant.Plugins.Popup;

namespace Sextant.Tests.Navigation;

/// <summary>Checks the popup stack service, popup events and background click adapter against models with random input.</summary>
public sealed partial class PopupNavigationTests
{
    /// <summary>The longest random operation sequence.</summary>
    private const int MaxOperations = 30;

    /// <summary>The largest overload number the invalid view property picks.</summary>
    private const int MaxOverload = 3;

    /// <summary>The largest seeded page kind.</summary>
    private const int MaxPageKind = 2;

    /// <summary>The kind of the pushing event entry.</summary>
    private const string PushingKind = "Pushing";

    /// <summary>The kind of the pushed event entry.</summary>
    private const string PushedKind = "Pushed";

    /// <summary>The kind of the popping event entry.</summary>
    private const string PoppingKind = "Popping";

    /// <summary>The kind of the popped event entry.</summary>
    private const string PoppedKind = "Popped";

    /// <summary>The kind of the navigating callback entry.</summary>
    private const string NavigatingKind = "NavigatingTo";

    /// <summary>The kind of the navigated callback entry.</summary>
    private const string NavigatedKind = "NavigatedTo";

    /// <summary>The kind of the destroy callback entry.</summary>
    private const string DestroyKind = "Destroy";

    /// <summary>The number of generated cases the current test checked.</summary>
    private int _runs;

    /// <summary>The popup operations a random sequence can contain.</summary>
    private enum PopupOperation
    {
        /// <summary>Pushes a view model.</summary>
        PushViewModel = 0,

        /// <summary>Pushes a view model created from its type.</summary>
        PushType = 1,

        /// <summary>Pushes a view model created from a generic type.</summary>
        PushGeneric = 2,

        /// <summary>Pushes a view model with a navigation parameter.</summary>
        PushParameterViewModel = 3,

        /// <summary>Pushes a view model created from its type, with a navigation parameter.</summary>
        PushParameterType = 4,

        /// <summary>Pushes a view model created from a generic type, with a navigation parameter.</summary>
        PushParameterGeneric = 5,

        /// <summary>Pops the top popup.</summary>
        Pop = 6,

        /// <summary>Removes the top popup.</summary>
        RemoveTop = 7,

        /// <summary>Removes a popup that is not on top.</summary>
        RemoveMiddle = 8,

        /// <summary>Removes a view model that was never pushed.</summary>
        RemoveUnknown = 9,

        /// <summary>Pops every popup.</summary>
        PopAll = 10,
    }

    /// <summary>Random popup operations keep the stack and its change history equal to a list model.</summary>
    /// <returns>The asynchronous test.</returns>
    [Test]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Task RandomPopupOperationsMatchAListModel() =>
        RunProperty(
            Gen.Select(
                Gen.Enum<PopupOperation>(),
                Gen.Bool,
                Gen.Bool,
                Gen.String,
                Gen.Int[0, 100],
                static (operation, animate, shortForm, contract, index) => new PopupStep(operation, animate, shortForm, contract, index)).Array[0, MaxOperations],
            CheckRandomPopups);

    /// <summary>A locator that finds no page or the wrong page type refuses every push and removal and leaves all state unchanged.</summary>
    /// <returns>The asynchronous test.</returns>
    [Test]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Task InvalidViewsAreRefusedWithoutChangingState() =>
        RunProperty(Gen.Select(Gen.String, Gen.Bool, Gen.Int[0, MaxOverload]), CheckInvalidView);

    /// <summary>Popup stack entries without a typed view model are skipped, and the others keep their order.</summary>
    /// <returns>The asynchronous test.</returns>
    [Test]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Task PopupStackListsOnlyPagesWithViewModels() =>
        RunProperty(Gen.Int[0, MaxPageKind].Array[0, MaxOperations], CheckSeededStack);

    /// <summary>A popup navigation event keeps the view model reference and the animation flag, and refuses a page without a view model.</summary>
    /// <returns>The asynchronous test.</returns>
    [Test]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Task PopupNavigationEventRoundTripsItsPage() =>
        RunProperty(Gen.Bool, CheckEventRoundTrip);

    /// <summary>Each background click gives one notification, and disposing detaches the handler.</summary>
    /// <returns>The asynchronous test.</returns>
    [Test]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Task BackgroundClicksGiveOneNotificationEach() =>
        RunProperty(Gen.Int[0, 50], CheckBackgroundClicks);

    /// <summary>Runs a random operation sequence against a service and the model.</summary>
    /// <param name="steps">The operations to run.</param>
    /// <returns>A task that completes after every operation was checked.</returns>
    private static async Task CheckRandomPopups(PopupStep[] steps)
    {
        using var view = new NavigationViewMock();
        PopupNavigationMock navigation = new();
        PlatformViewLocator locator = new() { Factory = static () => new SextantPopupPage<IViewModel>() };
        QueuedPopupFactory factory = new();
        using ExposedPopupService service = new(view, navigation, locator, factory);
        PopupStackModel model = new();
        using var pushing = service.Pushing.Subscribe(x => model.Log.Add(new(PushingKind, (RecordingPopup)x.ViewModel, x.IsAnimated, null)));
        using var pushed = service.Pushed.Subscribe(x => model.Log.Add(new(PushedKind, (RecordingPopup)x.ViewModel, x.IsAnimated, null)));
        using var popping = service.Popping.Subscribe(x => model.Log.Add(new(PoppingKind, (RecordingPopup)x.ViewModel, x.IsAnimated, null)));
        using var popped = service.Popped.Subscribe(x => model.Log.Add(new(PoppedKind, (RecordingPopup)x.ViewModel, x.IsAnimated, null)));
        foreach (var step in steps)
        {
            await Apply(service, factory, model, step);
            await model.AssertMatches(service);
        }
    }

    /// <summary>Runs one operation against the service and the model.</summary>
    /// <param name="service">The service under test.</param>
    /// <param name="factory">The factory that supplies the next view model.</param>
    /// <param name="model">The model.</param>
    /// <param name="step">The operation to run.</param>
    /// <returns>A task that completes after the operation.</returns>
    private static async Task Apply(ExposedPopupService service, QueuedPopupFactory factory, PopupStackModel model, PopupStep step)
    {
        var animate = step.Animate;
        var shortForm = step.Animate && step.Short;
        switch (step.Operation)
        {
            case PopupOperation.Pop:
            {
                if (model.Stack.Count > 0)
                {
                    await (shortForm ? service.PopPopup() : service.PopPopup(animate));
                    model.RemoveAt(model.Stack.Count - 1, animate);
                }

                break;
            }

            case PopupOperation.PopAll:
            {
                await (shortForm ? service.PopAllPopups() : service.PopAllPopups(animate));
                while (model.Stack.Count > 0)
                {
                    model.RemoveAt(model.Stack.Count - 1, animate);
                }

                break;
            }

            case PopupOperation.RemoveTop or PopupOperation.RemoveMiddle or PopupOperation.RemoveUnknown:
            {
                await ApplyRemove(service, model, step);
                break;
            }

            default:
            {
                await ApplyPush(service, factory, model, step);
                break;
            }
        }
    }

    /// <summary>Runs one removal against the service and the model.</summary>
    /// <param name="service">The service under test.</param>
    /// <param name="model">The model.</param>
    /// <param name="step">The removal to run.</param>
    /// <returns>A task that completes after the removal.</returns>
    private static async Task ApplyRemove(ExposedPopupService service, PopupStackModel model, PopupStep step)
    {
        var animate = step.Animate;
        var shortForm = step.Animate && step.Short;
        var index = -1;
        if (model.Stack.Count > 0)
        {
            index = step.Operation switch
            {
                PopupOperation.RemoveTop => model.Stack.Count - 1,
                PopupOperation.RemoveMiddle => step.Index % model.Stack.Count,
                _ => -1,
            };
        }

        var target = index >= 0 ? model.Stack[index] : new RecordingPopup(model.Log);
        await (shortForm ? service.RemovePopup(target) : service.RemovePopup(target, step.Contract, animate));
        if (index >= 0)
        {
            model.RemoveAt(index, animate);
        }
        else
        {
            model.AddRemovalEntries(target, animate);
        }
    }

    /// <summary>Runs one push against the service and the model.</summary>
    /// <param name="service">The service under test.</param>
    /// <param name="factory">The factory that supplies the next view model.</param>
    /// <param name="model">The model.</param>
    /// <param name="step">The push to run.</param>
    /// <returns>A task that completes after the push.</returns>
    private static async Task ApplyPush(ExposedPopupService service, QueuedPopupFactory factory, PopupStackModel model, PopupStep step)
    {
        var animate = step.Animate;
        var shortForm = step.Animate && step.Short;
        var contract = step.Contract;
        RecordingPopup viewModel = new(model.Log);
        factory.Next = viewModel;
        NavigationParameter parameter = [];
        INavigationParameter? expectedParameter = null;
        switch (step.Operation)
        {
            case PopupOperation.PushViewModel:
            {
                await (shortForm ? service.PushPopup(viewModel) : service.PushPopup(viewModel, contract, animate));
                break;
            }

            case PopupOperation.PushType:
            {
                await (shortForm ? service.PushPopup(typeof(RecordingPopup)) : service.PushPopup(typeof(RecordingPopup), contract, animate));
                break;
            }

            case PopupOperation.PushGeneric:
            {
                await (shortForm ? service.PushPopup<RecordingPopup>() : service.PushPopup<RecordingPopup>(contract, animate));
                break;
            }

            case PopupOperation.PushParameterViewModel:
            {
                expectedParameter = parameter;
                await (shortForm ? service.PushPopup(viewModel, parameter) : service.PushPopup(viewModel, parameter, contract, animate));
                break;
            }

            case PopupOperation.PushParameterType:
            {
                expectedParameter = parameter;
                await (shortForm ? service.PushPopup(typeof(RecordingPopup), parameter) : service.PushPopup(typeof(RecordingPopup), parameter, contract, animate));
                break;
            }

            default:
            {
                expectedParameter = parameter;
                await (shortForm ? service.PushPopup<RecordingPopup>(parameter) : service.PushPopup<RecordingPopup>(parameter, contract, animate));
                break;
            }
        }

        model.Push(viewModel, animate, expectedParameter);
    }

    /// <summary>Checks that a missing or wrong page type is refused with the view model type in the message.</summary>
    /// <param name="input">The contract, whether the locator finds no page, and the overload to call.</param>
    /// <returns>A task that completes after the assertions.</returns>
    private static async Task CheckInvalidView((string Contract, bool NoPage, int Overload) input)
    {
        using var view = new NavigationViewMock();
        PopupNavigationMock navigation = new();
        PlatformViewLocator locator = new() { Factory = input.NoPage ? static () => null : static () => new PageView() };
        QueuedPopupFactory factory = new();
        using ExposedPopupService service = new(view, navigation, locator, factory);
        List<PopupEntry> log = [];
        RecordingPopup viewModel = new(log);
        factory.Next = viewModel;
        var thrown = await CaptureInvalidOperation(() => input.Overload switch
        {
            0 => service.PushPopup(viewModel, input.Contract, true),
            1 => service.PushPopup(viewModel, new NavigationParameter(), input.Contract, true),
            MaxOverload => service.PushPopup(typeof(RecordingPopup), input.Contract, true),
            _ => service.RemovePopup(viewModel, input.Contract, true),
        });
        await Assert.That(thrown).IsNotNull();
        await Assert.That(thrown!.Message).Contains(typeof(RecordingPopup).FullName!);
        await Assert.That(service.PopupStack.Count).IsEqualTo(0);
        await Assert.That(service.Subject.Count).IsEqualTo(0);
        await Assert.That(navigation.PopupStack.Count).IsEqualTo(0);
        await Assert.That(log.Count).IsEqualTo(0);
    }

    /// <summary>Checks the popup stack against seeded platform pages.</summary>
    /// <param name="kinds">The page kind to seed for each position.</param>
    /// <returns>A task that completes after the assertions.</returns>
    private static async Task CheckSeededStack(int[] kinds)
    {
        using var view = new NavigationViewMock();
        PopupNavigationMock navigation = new();
        using ExposedPopupService service = new(view, navigation, new PlatformViewLocator(), new QueuedPopupFactory());
        List<PopupEntry> log = [];
        List<RecordingPopup> expected = [];
        foreach (var kind in kinds)
        {
            switch (kind)
            {
                case 0:
                {
                    navigation.Seed(new());
                    break;
                }

                case 1:
                {
                    navigation.Seed(new SextantPopupPage<IViewModel>());
                    break;
                }

                default:
                {
                    RecordingPopup viewModel = new(log);
                    navigation.Seed(new SextantPopupPage<IViewModel> { ViewModel = viewModel });
                    expected.Add(viewModel);
                    break;
                }
            }
        }

        await Assert.That(service.PopupStack.Count).IsEqualTo(expected.Count);
        for (var index = 0; index < expected.Count; index++)
        {
            await Assert.That(service.PopupStack[index]).IsSameReferenceAs(expected[index]);
        }
    }

    /// <summary>Checks that a popup event copies the view model and animation flag from its page.</summary>
    /// <param name="animated">The animation flag to pass.</param>
    /// <returns>A task that completes after the assertions.</returns>
    private static async Task CheckEventRoundTrip(bool animated)
    {
        RecordingPopup viewModel = new([]);
        PopupNavigationEvent navigationEvent = new(new SextantPopupPage<IViewModel> { ViewModel = viewModel }, animated);
        await Assert.That(navigationEvent.ViewModel).IsSameReferenceAs(viewModel);
        await Assert.That(navigationEvent.IsAnimated).IsEqualTo(animated);
        await Assert.That(() => new PopupNavigationEvent(new SextantPopupPage<IViewModel>(), animated)).Throws<InvalidOperationException>();
        await Assert.That(() => new PopupNavigationEvent(null!, animated)).Throws<ArgumentNullException>();
    }

    /// <summary>Checks that every raised click gives one notification and disposing removes the handler.</summary>
    /// <param name="clicks">The number of clicks to raise.</param>
    /// <returns>A task that completes after the assertions.</returns>
    private static async Task CheckBackgroundClicks(int clicks)
    {
        EventHandler? handler = null;
        var added = 0;
        var removed = 0;
        var received = 0;
        using (var subscription = PopupPageEvents.ObserveBackgroundClicks(
            x =>
            {
                added++;
                handler += x;
            },
            x =>
            {
                removed++;
                handler -= x;
            }).Subscribe(_ => received++))
        {
            for (var count = 0; count < clicks; count++)
            {
                handler?.Invoke(subscription, EventArgs.Empty);
            }

            await Assert.That(received).IsEqualTo(clicks);
        }

        handler?.Invoke(null, EventArgs.Empty);
        await Assert.That(received).IsEqualTo(clicks);
        await Assert.That(handler).IsNull();
        await Assert.That(added).IsEqualTo(1);
        await Assert.That(removed).IsEqualTo(added);
    }

    /// <summary>Runs a call and returns the invalid operation exception it throws, whether it throws at the call or when awaited.</summary>
    /// <param name="call">The call to run.</param>
    /// <returns>The exception, or null when the call completed.</returns>
    private static async Task<InvalidOperationException?> CaptureInvalidOperation(Func<IObservable<Unit>> call)
    {
        try
        {
            await call();
            return null;
        }
        catch (InvalidOperationException exception)
        {
            return exception;
        }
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

    /// <summary>One random popup operation.</summary>
    /// <param name="Operation">The operation to run.</param>
    /// <param name="Animate">Whether the operation animates.</param>
    /// <param name="Short">Whether to use an overload without the animation flag when animating.</param>
    /// <param name="Contract">The contract to pass.</param>
    /// <param name="Index">A value used to choose which popup to remove.</param>
    private readonly record struct PopupStep(PopupOperation Operation, bool Animate, bool Short, string Contract, int Index);

    /// <summary>A lifecycle callback or platform event, in the order it was observed.</summary>
    /// <param name="Kind">The callback or event name.</param>
    /// <param name="ViewModel">The view model it concerns.</param>
    /// <param name="Animated">The animation flag for platform events, otherwise null.</param>
    /// <param name="Parameter">The navigation parameter for lifecycle callbacks, otherwise null.</param>
    private readonly record struct PopupEntry(string Kind, RecordingPopup ViewModel, bool? Animated, INavigationParameter? Parameter);

    /// <summary>A model of the popup stack and everything that should have been observed.</summary>
    private sealed class PopupStackModel
    {
        /// <summary>Gets the expected popup stack.</summary>
        public List<RecordingPopup> Stack { get; } = [];

        /// <summary>Gets the callbacks and events actually observed.</summary>
        public List<PopupEntry> Log { get; } = [];

        /// <summary>Gets the callbacks and events that should have been observed.</summary>
        private List<PopupEntry> Expected { get; } = [];

        /// <summary>Models a push.</summary>
        /// <param name="viewModel">The pushed view model.</param>
        /// <param name="animate">The animation flag.</param>
        /// <param name="parameter">The navigation parameter, or null for a push without one.</param>
        public void Push(RecordingPopup viewModel, bool animate, INavigationParameter? parameter)
        {
            Stack.Add(viewModel);
            if (parameter is not null)
            {
                Expected.Add(new(NavigatingKind, viewModel, null, parameter));
            }

            Expected.Add(new(PushingKind, viewModel, animate, null));
            Expected.Add(new(PushedKind, viewModel, animate, null));
            if (parameter is not null)
            {
                Expected.Add(new(NavigatedKind, viewModel, null, parameter));
            }
        }

        /// <summary>Models removing a popup from the stack.</summary>
        /// <param name="index">The position to remove.</param>
        /// <param name="animate">The animation flag.</param>
        public void RemoveAt(int index, bool animate)
        {
            var viewModel = Stack[index];
            Stack.RemoveAt(index);
            AddRemovalEntries(viewModel, animate);
        }

        /// <summary>Models the events and destruction a removal causes.</summary>
        /// <param name="viewModel">The removed view model.</param>
        /// <param name="animate">The animation flag.</param>
        public void AddRemovalEntries(RecordingPopup viewModel, bool animate)
        {
            Expected.Add(new(PoppingKind, viewModel, animate, null));
            Expected.Add(new(DestroyKind, viewModel, null, null));
            Expected.Add(new(PoppedKind, viewModel, animate, null));
        }

        /// <summary>Checks the service stack, its history and the observed log equal the model.</summary>
        /// <param name="service">The service under test.</param>
        /// <returns>A task that completes after the assertions.</returns>
        public async Task AssertMatches(ExposedPopupService service)
        {
            await AssertSameStack(service.PopupStack);
            await AssertSameStack(service.Subject);
            await Assert.That(Log.Count).IsEqualTo(Expected.Count);
            for (var index = 0; index < Expected.Count; index++)
            {
                await Assert.That(Log[index]).IsEqualTo(Expected[index]);
            }
        }

        /// <summary>Checks an observed stack holds the same view models in the same order.</summary>
        /// <param name="actual">The observed stack.</param>
        /// <returns>A task that completes after the assertions.</returns>
        private async Task AssertSameStack(IReadOnlyList<IViewModel> actual)
        {
            await Assert.That(actual.Count).IsEqualTo(Stack.Count);
            for (var index = 0; index < Stack.Count; index++)
            {
                await Assert.That(actual[index]).IsSameReferenceAs(Stack[index]);
            }
        }
    }

    /// <summary>A popup view model that records lifecycle callbacks into a shared log.</summary>
    /// <param name="log">The log shared with the platform events.</param>
    private sealed class RecordingPopup(List<PopupEntry> log) : INavigable, IDestructible
    {
        /// <inheritdoc/>
        public string? Id => null;

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public IObservable<Unit> WhenNavigatingTo(INavigationParameter parameter) => Record(NavigatingKind, parameter);

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public IObservable<Unit> WhenNavigatedTo(INavigationParameter parameter) => Record(NavigatedKind, parameter);

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public IObservable<Unit> WhenNavigatedFrom(INavigationParameter parameter) => Observable.Return(Unit.Default);

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void Destroy() => log.Add(new(DestroyKind, this, null, null));

        /// <summary>Records a callback when the returned observable is subscribed to.</summary>
        /// <param name="kind">The callback name.</param>
        /// <param name="parameter">The parameter passed to the callback.</param>
        /// <returns>An observable that records the callback and completes.</returns>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private IObservable<Unit> Record(string kind, INavigationParameter parameter) =>
            Observable.Return(Unit.Default).Do(_ => log.Add(new(kind, this, null, parameter)));
    }

    /// <summary>Returns the view model the test queued for the next navigation.</summary>
    private sealed class QueuedPopupFactory : IViewModelFactory
    {
        /// <summary>Gets or sets the view model returned by the next call.</summary>
        public RecordingPopup? Next { get; set; }

        /// <inheritdoc/>
        public IViewModel Create(Type viewModelType, string? contract) => Next ?? throw new InvalidOperationException("No view model was queued.");
    }

    /// <summary>Exposes the protected popup history of the service.</summary>
    /// <param name="view">The navigation view.</param>
    /// <param name="popupNavigation">The popup provider.</param>
    /// <param name="viewLocator">The view locator.</param>
    /// <param name="viewModelFactory">The view model factory.</param>
    private sealed class ExposedPopupService(IView view, IPopupNavigation popupNavigation, IViewLocator viewLocator, IViewModelFactory viewModelFactory)
        : PopupViewStackServiceBase(view, popupNavigation, viewLocator, viewModelFactory, new Splat.WrappingFullLogger(new Splat.NullLogger()))
    {
        /// <summary>Gets the popup history the service has published.</summary>
        public IImmutableList<IViewModel> Subject => PopupSubject.Value;
    }
}
