// Copyright (c) ReactiveUI and Contributors. All rights reserved.
// ReactiveUI and Contributors licenses this file to you under the MIT license.
// See the LICENSE file in the project root for full license information.

using System.Reactive;
using System.Reactive.Linq;
using System.Runtime.CompilerServices;
using CsCheck;
using Sextant.Mocks;

namespace Sextant.Tests;

/// <summary>Checks <see cref="ParameterViewStackServiceBase"/> lifecycle callbacks against a model with random navigation.</summary>
public sealed partial class ParameterViewStackServiceBaseTests
{
    /// <summary>The longest random operation sequence.</summary>
    private const int MaxOperations = 40;

    /// <summary>The contract used for contract-carrying pushes.</summary>
    private const string Contract = "contract";

    /// <summary>The number of generated cases the current test checked.</summary>
    private int _runs;

    /// <summary>The navigation operations a random sequence can contain.</summary>
    private enum ParameterOperation
    {
        /// <summary>Pushes a page view model.</summary>
        PushPage = 0,

        /// <summary>Pushes a page view model and resets the stack.</summary>
        PushPageReset = 1,

        /// <summary>Pushes a page created from its type.</summary>
        PushPageByType = 2,

        /// <summary>Pushes a page created from a generic type.</summary>
        PushPageGeneric = 3,

        /// <summary>Pushes a modal view model.</summary>
        PushModal = 4,

        /// <summary>Pushes a modal created from its type.</summary>
        PushModalByType = 5,

        /// <summary>Pushes a modal created from a generic type.</summary>
        PushModalGeneric = 6,

        /// <summary>Pops the top page.</summary>
        PopPage = 7,
    }

    /// <summary>Random parameterized navigation keeps the stacks equal to a model and passes the parameter to every callback.</summary>
    /// <returns>The asynchronous test.</returns>
    [Test]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Task RandomParameterNavigationMatchesAListModel() =>
        RunProperty(Gen.Select(Gen.Enum<ParameterOperation>(), Gen.String).Array[0, MaxOperations], CheckRandomNavigation);

    /// <summary>Runs a random operation sequence against a service and the model.</summary>
    /// <param name="operations">The operations and the parameter key each one uses.</param>
    /// <returns>A task that completes after every operation was checked.</returns>
    private static async Task CheckRandomNavigation((ParameterOperation Operation, string Key)[] operations)
    {
        using var view = new NavigationViewMock();
        RecordingPageFactory factory = new();
        using var service = new ParameterViewStackService(view, factory, new Splat.WrappingFullLogger(new Splat.NullLogger()));
        ParameterModel model = new();
        foreach (var (operation, key) in operations)
        {
            RecordingPage page = new();
            factory.Next = page;
            NavigationParameter parameter = new() { [key] = key };
            if (operation == ParameterOperation.PopPage && model.Pages.Count == 0)
            {
                continue;
            }

            await Apply(service, page, parameter, model, operation);
            await model.AssertMatches(service);
        }

        await model.AssertEvents();
    }

    /// <summary>Runs one operation against the service and the model.</summary>
    /// <param name="service">The service under test.</param>
    /// <param name="page">The page the operation may push.</param>
    /// <param name="parameter">The navigation parameter to pass.</param>
    /// <param name="model">The model.</param>
    /// <param name="operation">The operation to run.</param>
    /// <returns>A task that completes after the operation.</returns>
    private static async Task Apply(ParameterViewStackService service, RecordingPage page, NavigationParameter parameter, ParameterModel model, ParameterOperation operation)
    {
        switch (operation)
        {
            case ParameterOperation.PushPage:
            {
                await service.PushPage(page, parameter);
                model.PushPage(page, parameter, false);
                break;
            }

            case ParameterOperation.PushPageReset:
            {
                await service.PushPage(page, parameter, Contract, true);
                model.PushPage(page, parameter, true);
                break;
            }

            case ParameterOperation.PushPageByType:
            {
                await service.PushPage(typeof(RecordingPage), parameter, null, false, false);
                model.PushPage(page, parameter, false);
                break;
            }

            case ParameterOperation.PushPageGeneric:
            {
                await service.PushPage<RecordingPage>(parameter, Contract, true, false);
                model.PushPage(page, parameter, true);
                break;
            }

            case ParameterOperation.PopPage:
            {
                await service.PopPage(parameter);
                model.PopPage(parameter);
                break;
            }

            default:
            {
                await ApplyModal(service, page, parameter, model, operation);
                break;
            }
        }
    }

    /// <summary>Runs one modal operation against the service and the model.</summary>
    /// <param name="service">The service under test.</param>
    /// <param name="page">The modal the operation pushes.</param>
    /// <param name="parameter">The navigation parameter to pass.</param>
    /// <param name="model">The model.</param>
    /// <param name="operation">The modal operation to run.</param>
    /// <returns>A task that completes after the operation.</returns>
    private static async Task ApplyModal(ParameterViewStackService service, RecordingPage page, NavigationParameter parameter, ParameterModel model, ParameterOperation operation)
    {
        switch (operation)
        {
            case ParameterOperation.PushModal:
            {
                await service.PushModal(page, parameter);
                break;
            }

            case ParameterOperation.PushModalByType:
            {
                await service.PushModal(typeof(RecordingPage), parameter, Contract, false);
                break;
            }

            default:
            {
                await service.PushModal<RecordingPage>(parameter);
                break;
            }
        }

        model.PushModal(page, parameter);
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

    /// <summary>A lifecycle callback and the parameter it received.</summary>
    /// <param name="Name">The callback name.</param>
    /// <param name="Parameter">The parameter passed to the callback.</param>
    private readonly record struct Callback(string Name, INavigationParameter? Parameter);

    /// <summary>A model of the page and modal stacks and the callbacks each page should have received.</summary>
    private sealed class ParameterModel
    {
        /// <summary>The expected callbacks of each page.</summary>
        private readonly Dictionary<RecordingPage, List<Callback>> _expected = [];

        /// <summary>Gets the expected page stack.</summary>
        public List<RecordingPage> Pages { get; } = [];

        /// <summary>Gets the expected modal stack.</summary>
        public List<RecordingPage> Modals { get; } = [];

        /// <summary>Models a page push.</summary>
        /// <param name="page">The pushed page.</param>
        /// <param name="parameter">The parameter passed.</param>
        /// <param name="reset">Whether the stack is replaced.</param>
        public void PushPage(RecordingPage page, NavigationParameter parameter, bool reset)
        {
            if (reset)
            {
                Pages.Clear();
            }

            Pages.Add(page);
            _expected[page] = [new(Navigating, parameter), new(Navigated, parameter)];
        }

        /// <summary>Models a modal push.</summary>
        /// <param name="page">The pushed modal.</param>
        /// <param name="parameter">The parameter passed.</param>
        public void PushModal(RecordingPage page, NavigationParameter parameter)
        {
            Modals.Add(page);
            _expected[page] = [new(Navigating, parameter), new(Navigated, parameter)];
        }

        /// <summary>Models popping the top page.</summary>
        /// <param name="parameter">The parameter passed.</param>
        public void PopPage(NavigationParameter parameter)
        {
            var popped = Pages[^1];
            Pages.RemoveAt(Pages.Count - 1);
            _expected[popped].Add(new(From, parameter));
            _expected[popped].Add(new(Destroyed, null));
            if (Pages.Count > 0)
            {
                _expected[Pages[^1]].Add(new(Navigated, parameter));
            }
        }

        /// <summary>Checks the observed stacks and top items equal the model.</summary>
        /// <param name="service">The service under test.</param>
        /// <returns>A task that completes after the assertions.</returns>
        public async Task AssertMatches(ParameterViewStackService service)
        {
            await AssertSameStack(await service.PageStack.FirstAsync(), Pages);
            await AssertSameStack(await service.ModalStack.FirstAsync(), Modals);
            if (Pages.Count > 0)
            {
                await Assert.That(await service.TopPage()).IsSameReferenceAs(Pages[^1]);
            }

            if (Modals.Count > 0)
            {
                await Assert.That(await service.TopModal()).IsSameReferenceAs(Modals[^1]);
            }
        }

        /// <summary>Checks every page received exactly the expected callbacks in order.</summary>
        /// <returns>A task that completes after the assertions.</returns>
        public async Task AssertEvents()
        {
            foreach (var (page, callbacks) in _expected)
            {
                await Assert.That(page.Callbacks).IsEquivalentTo(callbacks);
            }
        }

        /// <summary>Checks an observed stack holds the same pages in the same order.</summary>
        /// <param name="actual">The observed stack.</param>
        /// <param name="expected">The expected stack.</param>
        /// <returns>A task that completes after the assertions.</returns>
        private static async Task AssertSameStack(IReadOnlyList<IViewModel> actual, List<RecordingPage> expected)
        {
            await Assert.That(actual.Count).IsEqualTo(expected.Count);
            for (var index = 0; index < expected.Count; index++)
            {
                await Assert.That(actual[index]).IsSameReferenceAs(expected[index]);
            }
        }
    }

    /// <summary>A page that records each lifecycle callback with its parameter.</summary>
    [System.Diagnostics.DebuggerDisplay("RecordingPage: {Callbacks.Count}")]
    private sealed class RecordingPage : INavigable, IDestructible
    {
        /// <summary>Gets the callbacks, in the order they ran.</summary>
        public List<Callback> Callbacks { get; } = [];

        /// <inheritdoc/>
        public string? Id => null;

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public IObservable<Unit> WhenNavigatingTo(INavigationParameter parameter) => Record(Navigating, parameter);

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public IObservable<Unit> WhenNavigatedTo(INavigationParameter parameter) => Record(Navigated, parameter);

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public IObservable<Unit> WhenNavigatedFrom(INavigationParameter parameter) => Record(From, parameter);

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void Destroy() => Callbacks.Add(new(Destroyed, null));

        /// <summary>Records a callback when the returned observable is subscribed to.</summary>
        /// <param name="name">The callback name.</param>
        /// <param name="parameter">The parameter passed to the callback.</param>
        /// <returns>An observable that records the callback and completes.</returns>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private IObservable<Unit> Record(string name, INavigationParameter parameter) =>
            Observable.Return(Unit.Default).Do(_ => Callbacks.Add(new(name, parameter)));
    }

    /// <summary>Returns the page the test queued for the next navigation.</summary>
    private sealed class RecordingPageFactory : IViewModelFactory
    {
        /// <summary>Gets or sets the page returned by the next call.</summary>
        public RecordingPage? Next { get; set; }

        /// <inheritdoc/>
        public IViewModel Create(Type viewModelType, string? contract) => Next ?? throw new InvalidOperationException("No page was queued.");
    }
}
