using System;
using System.Collections.Generic;
using System.Reflection;
using ChromeCast.Desktop.AudioStreamer.Application.Interfaces;

namespace ChromeCast.Desktop.AudioStreamer.Test
{
    /// <summary>
    /// Implements an interface with only the methods that a test needs, the other methods do nothing.
    /// </summary>
    public class Fake<T> : DispatchProxy where T : class
    {
        private readonly Dictionary<string, Func<object[], object>> methods = new();

        public static T Create(Action<Dictionary<string, Func<object[], object>>> setup)
        {
            var proxy = Create<T, Fake<T>>();
            setup(((Fake<T>)(object)proxy).methods);
            return proxy;
        }

        protected override object Invoke(MethodInfo method, object[] args)
        {
            if (methods.TryGetValue(method.Name, out var implementation))
                return implementation(args);

            return method.ReturnType.IsValueType && method.ReturnType != typeof(void)
                ? Activator.CreateInstance(method.ReturnType)
                : null;
        }
    }

    public class FakeLogger : ILogger
    {
        public List<string> Lines { get; } = new();

        public void Log(string message) { lock (Lines) Lines.Add(message); }
        public void Log(Exception ex, string message = null) => Log($"{message} {ex}");
        public void SetCallback(Action<string> logCallback) { }
    }
}
