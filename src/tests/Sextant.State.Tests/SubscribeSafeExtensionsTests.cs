// Copyright (c) ReactiveUI and Contributors. All rights reserved.
// ReactiveUI and Contributors licenses this file to you under the MIT license.
// See the LICENSE file in the project root for full license information.

using System.Globalization;
using System.Reactive.Linq;
using System.Reactive.Subjects;
using System.Runtime.CompilerServices;
using CsCheck;
using Splat;

namespace Sextant.Tests;

/// <summary>Checks that a safe subscription reports errors once, logs the caller and never throws.</summary>
[System.Diagnostics.DebuggerDisplay("SubscribeSafeExtensionsTests: {_runs}")]
public sealed class SubscribeSafeExtensionsTests
{
    /// <summary>The most values a sequence emits before it ends.</summary>
    private const int MaxValues = 20;

    /// <summary>The number of generated cases the current test checked.</summary>
    private int _runs;

    /// <summary>The ways a sequence can end.</summary>
    private enum Ending
    {
        /// <summary>The sequence completes.</summary>
        Completed = 0,

        /// <summary>The sequence fails.</summary>
        Failed = 1,

        /// <summary>The sequence stays open.</summary>
        Open = 2,
    }

    /// <summary>The debugger callback runs exactly once when the sequence fails, and never otherwise, without throwing.</summary>
    /// <returns>The asynchronous test.</returns>
    [Test]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public Task DebuggerCallbackRunsOnlyForErrors() =>
        RunProperty(Gen.Select(Gen.Int[0, MaxValues], Gen.Enum<Ending>(), Gen.String, Gen.String, Gen.Int, Gen.String), CheckSequence);

    /// <summary>Subscribes to a random sequence and counts debugger callbacks and logged errors.</summary>
    /// <param name="input">The value count, how the sequence ends, the exception message, the caller name, the caller line and the caller path.</param>
    /// <returns>A task that completes after the assertions.</returns>
    private static async Task CheckSequence((int Values, Ending Ending, string Message, string Member, int Line, string Path) input)
    {
        RecordingLogger logger = new();
        AppLocator.CurrentMutable.UnregisterAll<ILogger>();
        AppLocator.CurrentMutable.RegisterConstant<ILogger>(logger);
        using Subject<int> source = new();
        var breaks = 0;
        var received = 0;
        using var subscription = SubscribeSafeExtensions.SubscribeSafeCore(source.Do(_ => received++), input.Member, input.Path, input.Line, () => breaks++);
        for (var value = 0; value < input.Values; value++)
        {
            source.OnNext(value);
        }

        switch (input.Ending)
        {
            case Ending.Failed:
            {
                source.OnError(new InvalidOperationException(input.Message));
                break;
            }

            case Ending.Completed:
            {
                source.OnCompleted();
                break;
            }

            default:
            {
                break;
            }
        }

        await Assert.That(received).IsEqualTo(input.Values);
        if (input.Ending != Ending.Failed)
        {
            await Assert.That(breaks).IsEqualTo(0);
            await Assert.That(logger.Messages.Count).IsEqualTo(0);
            return;
        }

        await Assert.That(breaks).IsEqualTo(1);
        await Assert.That(logger.Messages.Count).IsEqualTo(1);
        var logged = logger.Messages[0];
        await Assert.That(logged).Contains(input.Member);
        await Assert.That(logged).Contains(input.Path);
        await Assert.That(logged).Contains(input.Line.ToString(CultureInfo.InvariantCulture));
    }

    /// <summary>Runs a property and checks that at least one generated case was tested.</summary>
    /// <typeparam name="T">The generated case type.</typeparam>
    /// <param name="generator">The case generator.</param>
    /// <param name="check">The property to check for each case.</param>
    /// <returns>A task that completes after the property was checked.</returns>
    private async Task RunProperty<T>(Gen<T> generator, Func<T, Task> check)
    {
        // The service locator is global, so the cases run one at a time.
        await generator.SampleAsync(
            state =>
            {
                _ = Interlocked.Increment(ref _runs);
                return check(state);
            },
            threads: 1);
        await Assert.That(Volatile.Read(ref _runs)).IsGreaterThan(0);
    }

    /// <summary>A logger that keeps the messages it was asked to write.</summary>
    private sealed class RecordingLogger : ILogger
    {
        /// <summary>Gets the messages written so far.</summary>
        public List<string> Messages { get; } = [];

        /// <inheritdoc/>
        public LogLevel Level => LogLevel.Debug;

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void Write(string message, LogLevel logLevel) => Messages.Add(message);

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void Write(Exception exception, string message, LogLevel logLevel) => Write(message, logLevel);

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void Write(string message, Type type, LogLevel logLevel) => Write(message, logLevel);

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void Write(Exception exception, string message, Type type, LogLevel logLevel) => Write(message, type, logLevel);
    }
}
