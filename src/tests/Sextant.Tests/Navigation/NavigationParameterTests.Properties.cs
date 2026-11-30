// Copyright (c) ReactiveUI and Contributors. All rights reserved.
// ReactiveUI and Contributors licenses this file to you under the MIT license.
// See the LICENSE file in the project root for full license information.

using System.Runtime.CompilerServices;
using CsCheck;

namespace Sextant.Tests;

/// <summary>Groups the property checks of <see cref="NavigationParameter"/>.</summary>
public static partial class NavigationParameterTests
{
    /// <summary>Checks the typed accessors with random keys and values.</summary>
    [System.Diagnostics.DebuggerDisplay("TheTypedAccessors: {_runs}")]
    public sealed class TheTypedAccessors
    {
        /// <summary>The number of generated cases the current test checked.</summary>
        private int _runs;

        /// <summary>A stored value is returned unchanged, and an absent key returns the fallback.</summary>
        /// <returns>The asynchronous test.</returns>
        [Test]
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public Task StoredValuesAreReturnedAndAbsentKeysFallBack() =>
            RunProperty(Gen.Select(Gen.String, Gen.String, Gen.Int, Gen.Int), CheckStoredAndAbsent);

        /// <summary>Asking for a stored value as the wrong type throws instead of returning a wrong value.</summary>
        /// <returns>The asynchronous test.</returns>
        [Test]
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public Task WrongTypedReadsAreRefused() => RunProperty(Gen.Select(Gen.String, Gen.Int), CheckWrongType);

        /// <summary>Checks a stored value, an absent key and the fallback.</summary>
        /// <param name="state">The stored key, an unrelated key, the stored value and the fallback.</param>
        /// <returns>A task that completes after the assertions.</returns>
        private static async Task CheckStoredAndAbsent((string Key, string OtherKey, int Value, int Fallback) state)
        {
            NavigationParameter parameter = new() { [state.Key] = state.Value };
            await Assert.That(parameter.GetValue(state.Key, state.Fallback)).IsEqualTo(state.Value);
            await Assert.That(parameter.TryGetValue<int>(state.Key, out var found)).IsTrue();
            await Assert.That(found).IsEqualTo(state.Value);

            if (string.Equals(state.Key, state.OtherKey, StringComparison.Ordinal))
            {
                return;
            }

            await Assert.That(parameter.GetValue(state.OtherKey, state.Fallback)).IsEqualTo(state.Fallback);
            await Assert.That(parameter.TryGetValue<int>(state.OtherKey, out var missing)).IsFalse();
            await Assert.That(missing).IsEqualTo(0);
        }

        /// <summary>Checks that reading an integer as a string throws.</summary>
        /// <param name="state">The stored key and value.</param>
        /// <returns>A task that completes after the assertions.</returns>
        private static async Task CheckWrongType((string Key, int Value) state)
        {
            NavigationParameter parameter = new() { [state.Key] = state.Value };
            await Assert.That(() => parameter.GetValue(state.Key, string.Empty)).Throws<InvalidCastException>();
            await Assert.That(() => parameter.TryGetValue<string>(state.Key, out _)).Throws<InvalidCastException>();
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
    }
}
