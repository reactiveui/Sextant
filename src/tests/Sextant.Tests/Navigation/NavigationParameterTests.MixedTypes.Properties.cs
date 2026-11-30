// Copyright (c) ReactiveUI and Contributors. All rights reserved.
// ReactiveUI and Contributors licenses this file to you under the MIT license.
// See the LICENSE file in the project root for full license information.

using System.Runtime.CompilerServices;
using CsCheck;

namespace Sextant.Tests;

/// <summary>Checks <see cref="NavigationParameter"/> against a dictionary model and with values of mixed types.</summary>
public static partial class NavigationParameterTests
{
    /// <summary>Checks the parameter against a dictionary model and the cast rules for stored values.</summary>
    [System.Diagnostics.DebuggerDisplay("TheDictionaryModel: {_runs}")]
    public sealed class TheDictionaryModel
    {
        /// <summary>The most operations in a random sequence.</summary>
        private const int MaxOperations = 40;

        /// <summary>The stored int value.</summary>
        private const int IntValue = 7;

        /// <summary>The stored long value.</summary>
        private const long LongValue = 7L;

        /// <summary>The stored string value.</summary>
        private const string TextValue = "text";

        /// <summary>The stored double value.</summary>
        private const double DoubleValue = 1.5;

        /// <summary>The keys the random operations use, including awkward ones.</summary>
        private static readonly string[] Keys = [string.Empty, " ", "a", "A", "é", "key with spaces"];

        /// <summary>The fixed unique value stored for the Guid kind.</summary>
        private static readonly Guid GuidValue = Guid.NewGuid();

        /// <summary>The number of generated cases the current test checked.</summary>
        private int _runs;

        /// <summary>The operations a random sequence can contain.</summary>
        private enum Operation
        {
            /// <summary>Removes a key.</summary>
            Remove = 0,

            /// <summary>Sets a key to a value.</summary>
            Set = 1,
        }

        /// <summary>The kinds of value a test can store.</summary>
        private enum StoredKind
        {
            /// <summary>An int.</summary>
            Int = 0,

            /// <summary>A long.</summary>
            Long = 1,

            /// <summary>A string.</summary>
            Text = 2,

            /// <summary>A double.</summary>
            Double = 3,

            /// <summary>A Guid.</summary>
            Guid = 4,

            /// <summary>A null.</summary>
            Null = 5,
        }

        /// <summary>Random insert, overwrite and remove operations leave both accessors in agreement with a dictionary.</summary>
        /// <returns>The asynchronous test.</returns>
        [Test]
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public Task RandomOperationsMatchADictionary() =>
            RunProperty(Gen.Select(Gen.Enum<Operation>(), Gen.Int[0, Keys.Length - 1], Gen.Enum<StoredKind>()).Array[0, MaxOperations], CheckModel);

        /// <summary>A stored value reads back as its exact type and as object, and other value types are refused.</summary>
        /// <returns>The asynchronous test.</returns>
        [Test]
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public Task MixedTypesFollowTheUnboxingRules() =>
            RunProperty(Gen.Select(Gen.Enum<StoredKind>(), Gen.String), CheckMixedTypes);

        /// <summary>Creates the stored value for a kind.</summary>
        /// <param name="kind">The kind of value.</param>
        /// <returns>The value.</returns>
        private static object? CreateValue(StoredKind kind) => kind switch
        {
            StoredKind.Int => IntValue,
            StoredKind.Long => LongValue,
            StoredKind.Text => TextValue,
            StoredKind.Double => DoubleValue,
            StoredKind.Guid => GuidValue,
            _ => null,
        };

        /// <summary>Applies random operations to the parameter and a dictionary and compares them.</summary>
        /// <param name="operations">The operation, key index and value kind of each step.</param>
        /// <returns>A task that completes after the assertions.</returns>
        private static async Task CheckModel((Operation Operation, int Key, StoredKind Kind)[] operations)
        {
            NavigationParameter parameter = [];
            Dictionary<string, object?> model = [];
            foreach (var (operation, keyIndex, kind) in operations)
            {
                var key = Keys[keyIndex];
                if (operation == Operation.Remove)
                {
                    _ = parameter.Remove(key);
                    _ = model.Remove(key);
                    continue;
                }

                var value = CreateValue(kind);
                parameter[key] = value!;
                model[key] = value;
            }

            await Assert.That(parameter.Count).IsEqualTo(model.Count);
            foreach (var key in Keys)
            {
                await AssertKey(parameter, model, key);
            }
        }

        /// <summary>Checks both accessors for one key.</summary>
        /// <param name="parameter">The parameter under test.</param>
        /// <param name="model">The model.</param>
        /// <param name="key">The key to check.</param>
        /// <returns>A task that completes after the assertions.</returns>
        private static async Task AssertKey(NavigationParameter parameter, Dictionary<string, object?> model, string key)
        {
            var present = model.TryGetValue(key, out var expected);
            var sentinel = new object();
            await Assert.That(parameter.TryGetValue(key, out object? found)).IsEqualTo(present);
            await Assert.That(parameter.GetValue(key, sentinel)).IsEqualTo(present ? expected : sentinel);
            await Assert.That(found).IsEqualTo(present ? expected : null);
            if (expected is int stored)
            {
                await Assert.That(parameter.GetValue(key, -1)).IsEqualTo(stored);
            }
            else if (!present)
            {
                await Assert.That(parameter.GetValue(key, -1)).IsEqualTo(-1);
            }
        }

        /// <summary>Reads one stored value with the matching, the object and a mismatched type.</summary>
        /// <param name="input">The value kind and the key to store it under.</param>
        /// <returns>A task that completes after the assertions.</returns>
        private static async Task CheckMixedTypes((StoredKind Kind, string Key) input)
        {
            var value = CreateValue(input.Kind);
            NavigationParameter parameter = new() { [input.Key] = value! };
            await Assert.That(parameter.GetValue(input.Key, new object())).IsEqualTo(value);
            if (input.Kind != StoredKind.Null)
            {
                await AssertExactRead(parameter, input.Key, input.Kind);
                return;
            }

            int? nullableFallback = 1;
            await Assert.That(parameter.GetValue(input.Key, "fallback")).IsNull();
            await Assert.That(parameter.GetValue(input.Key, nullableFallback)).IsNull();

            // Unboxing null into a value type that is not nullable has no value to return.
            await Assert.That(() => parameter.GetValue(input.Key, 1)).Throws<NullReferenceException>();
        }

        /// <summary>Checks the exact type reads back and a different value type is refused.</summary>
        /// <param name="parameter">The parameter holding one non-null value.</param>
        /// <param name="key">The key of the value.</param>
        /// <param name="kind">The kind of the stored value.</param>
        /// <returns>A task that completes after the assertions.</returns>
        private static async Task AssertExactRead(NavigationParameter parameter, string key, StoredKind kind)
        {
            switch (kind)
            {
                case StoredKind.Int:
                {
                    int? nullableFallback = null;
                    await Assert.That(parameter.GetValue(key, -1)).IsEqualTo(IntValue);
                    await Assert.That(parameter.GetValue(key, nullableFallback)).IsEqualTo(IntValue);
                    await Assert.That(() => parameter.GetValue(key, 1L)).Throws<InvalidCastException>();
                    break;
                }

                case StoredKind.Long:
                {
                    await Assert.That(parameter.GetValue(key, -1L)).IsEqualTo(LongValue);
                    await Assert.That(() => parameter.GetValue(key, 1)).Throws<InvalidCastException>();
                    break;
                }

                case StoredKind.Text:
                {
                    await Assert.That(parameter.GetValue(key, string.Empty)).IsEqualTo(TextValue);
                    await Assert.That(() => parameter.GetValue(key, 1)).Throws<InvalidCastException>();
                    break;
                }

                case StoredKind.Double:
                {
                    await Assert.That(parameter.GetValue(key, -1.0)).IsEqualTo(DoubleValue);
                    await Assert.That(() => parameter.GetValue(key, 1F)).Throws<InvalidCastException>();
                    break;
                }

                default:
                {
                    await Assert.That(parameter.GetValue(key, Guid.Empty)).IsEqualTo(GuidValue);
                    await Assert.That(() => parameter.GetValue(key, 1)).Throws<InvalidCastException>();
                    break;
                }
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
    }
}
