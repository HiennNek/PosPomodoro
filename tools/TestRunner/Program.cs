using System.Reflection;
using Xunit;
using Xunit.Sdk;

namespace PosturePomodoro.TestRunner;

/// <summary>
/// Minimal in-process xUnit runner. The standard `dotnet test` host cannot be
/// used when Smart App Control blocks unsigned testhost binaries, so this
/// executable can be loaded from memory by scripts/test-inproc.ps1 instead.
/// </summary>
public static class Program
{
    public static int Main()
    {
        var assembly = typeof(Program).Assembly;
        var passed = 0;
        var failed = 0;
        var skipped = 0;

        foreach (var type in assembly.GetTypes()
                     .Where(t => t.IsClass && !t.IsAbstract)
                     .OrderBy(t => t.FullName, StringComparer.Ordinal))
        {
            foreach (var method in type.GetMethods(
                         BindingFlags.Public | BindingFlags.NonPublic |
                         BindingFlags.Instance | BindingFlags.Static))
            {
                var facts = method.GetCustomAttributes<FactAttribute>(inherit: true).ToArray();
                if (facts.Length == 0)
                {
                    continue;
                }

                var theory = method.GetCustomAttributes<TheoryAttribute>(inherit: true).Any();
                if (theory)
                {
                    var data = method.GetCustomAttributes<DataAttribute>(inherit: true)
                        .SelectMany(attribute => attribute.GetData(method));
                    foreach (var arguments in data)
                    {
                        Run(type, method, arguments, ref passed, ref failed, ref skipped);
                    }

                    continue;
                }

                if (!string.IsNullOrEmpty(facts[0].Skip))
                {
                    skipped++;
                    Console.WriteLine($"SKIP {type.Name}.{method.Name}: {facts[0].Skip}");
                    continue;
                }

                Run(type, method, Array.Empty<object>(), ref passed, ref failed, ref skipped);
            }
        }

        Console.WriteLine();
        Console.WriteLine($"{passed} passed, {failed} failed, {skipped} skipped.");
        return failed == 0 ? 0 : 1;
    }

    private static void Run(
        Type type,
        MethodInfo method,
        object[] arguments,
        ref int passed,
        ref int failed,
        ref int skipped)
    {
        var name = type.Name + "." + method.Name;
        if (arguments.Length > 0)
        {
            name += "(" + string.Join(", ", arguments.Select(Format)) + ")";
        }

        object? instance = null;
        try
        {
            instance = method.IsStatic ? null : Activator.CreateInstance(type);
            method.Invoke(instance, arguments);
            passed++;
            Console.WriteLine($"PASS {name}");
        }
        catch (TargetInvocationException ex)
        {
            failed++;
            var inner = ex.InnerException ?? ex;
            Console.WriteLine($"FAIL {name}: {inner.GetType().Name}: {inner.Message}");
            if (inner.StackTrace is { } trace)
            {
                Console.WriteLine(trace);
            }
        }
        catch (Exception ex)
        {
            failed++;
            Console.WriteLine($"FAIL {name}: {ex.GetType().Name}: {ex.Message}");
        }
        finally
        {
            if (instance is IDisposable disposable)
            {
                try
                {
                    disposable.Dispose();
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"WARN {name}: dispose threw {ex.GetType().Name}: {ex.Message}");
                }
            }
        }
    }

    private static string Format(object? value) => value switch
    {
        null => "null",
        string text => "\"" + text + "\"",
        _ => value.ToString() ?? string.Empty
    };
}
