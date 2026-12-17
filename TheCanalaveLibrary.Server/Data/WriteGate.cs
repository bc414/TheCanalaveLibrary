using System.Reflection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace TheCanalaveLibrary.Server;

/// <summary>
/// Runs a DI scope's service calls one at a time and leaves the scope's <see cref="ApplicationDbContext"/>
/// tracking nothing after each, success or failure. A Blazor circuit's scope, and with it the write context,
/// lives as long as the circuit: without the gate a failed save's pending changes and an earlier call's
/// tracked rows reached the circuit's next write, and two writes started together (a double click) ran on
/// the one context at once. A call made inside a gated call (one service calling another) is part of it:
/// it neither waits nor clears. An HTTP request's scope is left ungated (see <see cref="Wrap{TService}"/>).
/// Every Core interface whose server implementation reaches the write context is registered through
/// <see cref="WriteGateRegistration.AddGatedScoped{TService,TImpl}"/>, or the scope's gate's
/// <see cref="Wrap{TService}"/>; <c>WriteGateTests</c> fails on one that is not.
/// </summary>
public sealed class WriteGate(ApplicationDbContext writeDb, IServiceProvider scope) : IDisposable
{
    private static readonly AsyncLocal<WriteGate?> Running = new();
    private readonly SemaphoreSlim turn = new(1, 1);
    private bool disposed;

    /// <summary>Returns <paramref name="inner"/> behind this gate, or <paramref name="inner"/> itself in an HTTP request's scope.</summary>
    public TService Wrap<TService>(TService inner) where TService : class
    {
        // A request's scope ends with the request, and Identity's UserManager keeps the signed-in user tracked
        // on this context across its own calls there (the Account pages), which a clear would detach mid-page.
        if (scope.GetService<IHttpContextAccessor>()?.HttpContext?.RequestServices == scope)
            return inner;

        TService proxy = DispatchProxy.Create<TService, GatedProxy<TService>>();
        GatedProxy<TService> gated = (GatedProxy<TService>)(object)proxy;
        gated.Inner = inner;
        gated.Gate = this;
        return proxy;
    }

    public void Dispose() => disposed = true;

    private async Task RunAsync(Func<Task> call)
    {
        if (Running.Value == this)
        {
            await call();
            return;
        }

        await turn.WaitAsync();
        try
        {
            // Queued behind a call that was still running when the scope (a closed circuit) was disposed.
            // Blazor drops a canceled component load without logging it.
            if (disposed)
                throw new OperationCanceledException();
            Running.Value = this;
            await call();
        }
        finally
        {
            if (!disposed)
                writeDb.ChangeTracker.Clear();
            turn.Release();
        }
    }

    private async Task<T> RunTypedAsync<T>(Func<object?> call)
    {
        T result = default!;
        await RunAsync(async () => result = await (Task<T>)call()!);
        return result;
    }

    internal class GatedProxy<TService> : DispatchProxy where TService : class
    {
        private static readonly MethodInfo RunTyped =
            typeof(WriteGate).GetMethod(nameof(RunTypedAsync), BindingFlags.NonPublic | BindingFlags.Instance)!;

        internal TService Inner { get; set; } = null!;
        internal WriteGate Gate { get; set; } = null!;

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            MethodInfo method = targetMethod!;
            object? Call() => method.Invoke(Inner, BindingFlags.DoNotWrapExceptions, null, args, null);

            Type returns = method.ReturnType;
            if (returns == typeof(Task))
                return Gate.RunAsync(() => (Task)Call()!);
            if (returns.IsGenericType && returns.GetGenericTypeDefinition() == typeof(Task<>))
                return RunTyped.MakeGenericMethod(returns.GenericTypeArguments[0])
                    .Invoke(Gate, BindingFlags.DoNotWrapExceptions, null, [(Func<object?>)Call], null);
            // Runs ungated; WriteGateTests refuses any gated interface member that returns neither Task nor Task<T>.
            return Call();
        }
    }
}

public static class WriteGateRegistration
{
    /// <summary>Registers <typeparamref name="TImpl"/> and serves <typeparamref name="TService"/> as it, behind the scope's <see cref="WriteGate"/>.</summary>
    public static IServiceCollection AddGatedScoped<TService, TImpl>(this IServiceCollection services)
        where TService : class where TImpl : class, TService
    {
        services.TryAddScoped<WriteGate>();
        services.AddScoped<TImpl>();
        return services.AddScoped(sp => sp.GetRequiredService<WriteGate>().Wrap<TService>(sp.GetRequiredService<TImpl>()));
    }
}
