using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using MessagePack;
using MessagePack.Formatters;

namespace Exceptionless.MessagePack {
    /// <summary>
    /// Writes nil instead of an object that is already being written, so circular references can't overflow the stack.
    /// </summary>
    internal sealed class CircularReferenceFormatter<T> : IMessagePackFormatter<T> {
        private readonly IMessagePackFormatter<T> _formatter;

        public CircularReferenceFormatter(IMessagePackFormatter<T> formatter) {
            _formatter = formatter;
        }

        public void Serialize(ref MessagePackWriter writer, T value, MessagePackSerializerOptions options) {
            if (value is null) {
                _formatter.Serialize(ref writer, value, options);
                return;
            }

            var tracker = CircularReferenceTracker.Current;
            if (!tracker.TryEnter(value, _formatter, options.Security.MaximumObjectGraphDepth)) {
                writer.WriteNil();
                return;
            }

            try {
                _formatter.Serialize(ref writer, value, options);
            } finally {
                tracker.Exit();
            }
        }

        public T Deserialize(ref MessagePackReader reader, MessagePackSerializerOptions options) {
            return _formatter.Deserialize(ref reader, options);
        }
    }

    /// <summary>
    /// The objects the current thread is writing, outermost first.
    /// </summary>
    internal sealed class CircularReferenceTracker {
        // Objects that refer to each other can be reached by a huge number of paths. After this many objects
        // inside a loop, each object is written only once more.
        private const int MAX_OBJECTS_IN_LOOP = 1000;

        [ThreadStatic] private static CircularReferenceTracker? _current;

        private readonly List<KeyValuePair<object, object>> _active = new List<KeyValuePair<object, object>>();
        private int _loopStart = Int32.MaxValue;
        private int _objectsInLoop;
        // Only created once a loop is found.
        private HashSet<object>? _written;

        public static CircularReferenceTracker Current => _current ??= new CircularReferenceTracker();

        public bool TryEnter(object value, object formatter, int maxDepth) {
            // Anything nested deeper can't be read back.
            if (_active.Count >= maxDepth)
                return false;

            for (int index = 0; index < _active.Count; index++) {
                // A formatter for a base type passes the same object on to the formatter for its actual type, which isn't a loop.
                if (!ReferenceEquals(_active[index].Key, value) || !ReferenceEquals(_active[index].Value, formatter))
                    continue;

                _loopStart = Math.Min(_loopStart, index);
                _written ??= new HashSet<object>(ReferenceComparer.Instance);
                return false;
            }

            if (_written is not null && ++_objectsInLoop > MAX_OBJECTS_IN_LOOP && _written.Contains(value))
                return false;

            _active.Add(new KeyValuePair<object, object>(value, formatter));
            return true;
        }

        public void Exit() {
            int index = _active.Count - 1;
            object value = _active[index].Key;
            _active.RemoveAt(index);

            if (index <= _loopStart) {
                // The whole loop has been written. Objects outside of it are not affected.
                _loopStart = Int32.MaxValue;
                _objectsInLoop = 0;
                _written = null;
            } else {
                _written?.Add(value);
            }
        }

        private sealed class ReferenceComparer : IEqualityComparer<object> {
            public static readonly ReferenceComparer Instance = new ReferenceComparer();

            bool IEqualityComparer<object>.Equals(object x, object y) => ReferenceEquals(x, y);

            int IEqualityComparer<object>.GetHashCode(object obj) => RuntimeHelpers.GetHashCode(obj);
        }
    }
}
