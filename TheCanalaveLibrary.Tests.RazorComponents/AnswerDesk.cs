using System.Collections;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Reflection;
using System.Security.Claims;
using System.Text.RegularExpressions;
using Bunit;
using Bunit.TestDoubles;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using TheCanalaveLibrary.Core;
using TheCanalaveLibrary.SharedUI;

namespace TheCanalaveLibrary.Tests.RazorComponents;

/// <summary>
/// Stands in for every service of a component at once. Each call is answered with data made up from its result
/// type and the first id it was asked with, so that two entities' pages never read alike, and each answer waits
/// at the desk until <see cref="SettleAsync"/> gives it out, on the renderer's own dispatcher. A test can hold one
/// back (<see cref="HoldCall"/>, <see cref="HoldNext"/>) and give it out last (<see cref="ReleaseAsync"/>), as a
/// slow request answers after the ones made since. The viewer is user <see cref="Viewer"/>, a moderator who owns
/// what is read.
/// </summary>
internal sealed class AnswerDesk : BunitContext
{
    public const int Viewer = 3;

    private readonly ConcurrentQueue<Answer> _waiting = new(); // a call made after a lost one's time limit comes from the dispatcher's own thread
    private int _callsUntilHeld = int.MaxValue;
    private string? _heldMethod;
    private Exception? _heldRefusal;
    private Answer? _held;
    private (string Method, Exception Refusal)? _refused;

    private sealed record Answer(string Method, Action Give);

    /// <param name="services">Registers what the desk does not stand in for, such as a <see cref="CircuitJSRuntime"/>.</param>
    public AnswerDesk(Action<IServiceCollection>? services = null)
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        JSInterop.Setup<bool>("canalaveDeviceStore.save", _ => true).SetResult(true); // unasked, a device that refuses
        services?.Invoke(Services);
        Services.AddLogging(logging => logging.AddProvider(Log));
        Services.AddScoped<DeviceStore>();
        Services.AddScoped<ManualTreeStore>();
        Services.AddSingleton<IToastService>(new ToastService());
        Services.AddSingleton<ISpriteReadService>(new OptimisticSpriteReadService("/sprites/themes"));
        foreach (Type service in typeof(IStoryReadService).Assembly.GetTypes().Append(typeof(IPublicUrlProvider))
                     .Where(t => t.IsInterface && (t.Name.EndsWith("Service") || t.Name.EndsWith("Allocator")
                         || t == typeof(IPublicUrlProvider) || t == typeof(IActiveUserContext)))
                     .Where(t => Services.All(s => s.ServiceType != t)))
        {
            object proxy = typeof(DispatchProxy).GetMethod(nameof(DispatchProxy.Create), 2, [])!
                .MakeGenericMethod(service, typeof(Clerk)).Invoke(null, null)!;
            ((Clerk)proxy).Desk = this;
            Services.AddSingleton(service, proxy);
        }
        this.AddPersistentComponentState(); // the bell injects it
        this.AddAuthorization().SetAuthorized("viewer").SetRoles("Moderator", "Admin")
            .SetClaims(new Claim(ClaimTypes.NameIdentifier, Viewer.ToString()));
        Services.GetRequiredService<NavigationManager>().OnNotFound += (_, _) => NotFounds++;
    }

    /// <summary>How often a page has answered not found.</summary>
    public int NotFounds { get; private set; }

    public BunitNavigationManager Navigation => Services.GetRequiredService<BunitNavigationManager>();

    /// <summary>What the components logged.</summary>
    public CapturingLoggerProvider Log { get; } = new();

    /// <summary>Every call made, as <c>Method(argument, …)</c>.</summary>
    public List<string> Calls { get; } = [];

    /// <summary>What every call was made with, for what its text in <see cref="Calls"/> does not show.</summary>
    public List<object?> Arguments { get; } = [];

    /// <summary>While set, a read that may answer null does, as for an entity that is not there.</summary>
    public bool NothingThere { get; set; }

    /// <summary>What a method is answered with from now on in place of the data made up, such as a list without what an
    /// accepted write has taken off it. A vouch goes at the first press, as one without a note does.</summary>
    public Dictionary<string, object?> Answers { get; } = new() { [nameof(IFollowingWriteService.RemoveVouchAsync)] = true };

    /// <summary>The held call's method, null while none has been held.</summary>
    public string? Held => _held?.Method;

    /// <summary>The component that made the held call.</summary>
    public Type? HeldBy { get; private set; }

    /// <summary>Holds the <paramref name="nth"/> call from now on, counted from 1, which <paramref name="refusal"/>
    /// then answers if given.</summary>
    public void HoldCall(int nth, Exception? refusal = null)
    {
        _callsUntilHeld = nth;
        _heldRefusal = refusal;
        _held = null;
    }

    /// <summary>Holds the next call of <paramref name="method"/>, which <paramref name="refusal"/> then answers if given.</summary>
    public void HoldNext(string method, Exception? refusal = null)
    {
        _heldMethod = method;
        _heldRefusal = refusal;
        _held = null;
    }

    /// <summary>Has <paramref name="refusal"/> answer the next call of <paramref name="method"/> in its turn, while
    /// another call stays held.</summary>
    public void RefuseNext(string method, Exception refusal) => _refused = (method, refusal);

    /// <summary>Opens <paramref name="component"/> with the parameters given, its calls still to be answered.</summary>
    public IRenderedComponent<DynamicComponent> Open(Type component, IReadOnlyDictionary<string, object?> parameters) =>
        Render<DynamicComponent>(p => p.Add(c => c.Type, component).Add(c => c.Parameters, new Dictionary<string, object>(parameters!)));

    /// <summary>Gives the component new parameters in place, as the router does, or makes it anew with them where the router
    /// does that (<see cref="NewAtEachAddressAttribute"/>).</summary>
    public static void Move(IRenderedComponent<DynamicComponent> cut, IReadOnlyDictionary<string, object?> parameters)
    {
        Type component = cut.Instance.Type;
        if (IsMadeAnew(component)) cut.Render(p => p.Add(c => c.Type, typeof(Nothing)).Add(c => c.Parameters, null));
        cut.Render(p => p.Add(c => c.Type, component).Add(c => c.Parameters, new Dictionary<string, object>(parameters!)));
    }

    public static bool IsMadeAnew(Type page) => page.IsDefined(typeof(NewAtEachAddressAttribute), false);

    private sealed class Nothing : ComponentBase;

    /// <summary>The component's markup without the handler ids each render numbers anew, and the ids an instance
    /// makes up.</summary>
    public static string Shows(IRenderedComponent<IComponent> cut) =>
        Regex.Replace(Regex.Replace(cut.Markup, @"\s*blazor:[\w:-]+=""[^""]*""", ""), @"(?<![A-Za-z0-9])([0-9a-f]{8}|[0-9a-f]{32})\b", "#");

    /// <summary>Gives out every waiting answer, in turn, and those of the calls each leads to.</summary>
    public async Task SettleAsync()
    {
        async Task<Answer?> nextAsync()
        {
            await Renderer.Dispatcher.InvokeAsync(() => { }); // what makes a call may still wait its turn there
            return _waiting.TryDequeue(out Answer? answer) ? answer : null;
        }
        while (await nextAsync() is { } answer)
            await Renderer.Dispatcher.InvokeAsync(answer.Give);
        if (Renderer.UnhandledException.IsCompleted) throw await Renderer.UnhandledException;
    }

    public async Task ReleaseAsync()
    {
        await Renderer.Dispatcher.InvokeAsync(_held!.Give);
        await SettleAsync();
    }

    private Task<T> Take<T>(string method, T value)
    {
        // Continuations run inline, so an answer is wholly taken in before the next is given out.
        TaskCompletionSource<T> answer = new();
        bool held = --_callsUntilHeld == 0 || method == _heldMethod;
        Exception? refusal = held ? _heldRefusal : null;
        if (!held && method == _refused?.Method) (refusal, _refused) = (_refused.Value.Refusal, null);
        Answer waiting = new(method, () =>
        {
            if (refusal is null) answer.SetResult(value);
            else answer.SetException(refusal);
        });
        if (held)
        {
            (_held, _heldMethod, _heldRefusal) = (waiting, null, null);
            HeldBy = new StackTrace().GetFrames()
                .Select(f => f.GetMethod()?.DeclaringType).Select(t => t?.DeclaringType ?? t) // an async method's own type is nested
                .FirstOrDefault(t => typeof(ComponentBase).IsAssignableFrom(t));
        }
        else
        {
            _waiting.Enqueue(waiting);
        }
        return answer.Task;
    }

    /// <summary>One service's stand-in at the desk.</summary>
    public class Clerk : DispatchProxy
    {
        internal AnswerDesk Desk { get; set; } = null!;

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            MethodInfo method = targetMethod!;
            Type result = method.ReturnType;
            Desk.Calls.Add($"{method.Name}({string.Join(", ", args ?? [])})");
            Desk.Arguments.AddRange(args ?? []);
            if (result == typeof(Task)) return Desk.Take(method.Name, true);
            if (!result.IsGenericType || result.GetGenericTypeDefinition() != typeof(Task<>))
                return result == typeof(void) ? null : Sample.Of(result, method.Name, Sample.IdIn(method, args));

            Type answer = result.GetGenericArguments()[0];
            bool mayBeNull = Nullable.GetUnderlyingType(answer) is not null
                || new NullabilityInfoContext().Create(method.ReturnParameter).GenericTypeArguments[0].ReadState == NullabilityState.Nullable;
            object? value = Desk.Answers.TryGetValue(method.Name, out object? given) ? given
                : Desk.NothingThere && mayBeNull ? null
                : typeof(IDictionary).IsAssignableFrom(Sample.Concrete(answer)) ? Sample.Keyed(answer, args)
                : Sample.Of(answer, method.Name, Sample.IdIn(method, args));
            return typeof(AnswerDesk).GetMethod(nameof(Take), BindingFlags.NonPublic | BindingFlags.Instance)!
                .MakeGenericMethod(answer).Invoke(Desk, [method.Name, value]);
        }
    }

    /// <summary>Data made up from a type and an id: text and ids carry the id, a list holds two of its element.</summary>
    private static class Sample
    {
        public static object? Of(Type type, string name, long id, int depth = 0)
        {
            Type t = Nullable.GetUnderlyingType(type) ?? type;
            if (t != type && name.StartsWith("Parent")) return null; // top-level folders and comments
            if (t == typeof(string)) return name.EndsWith("Url") ? $"/{name}/{id}" : $"{name} {id}";
            if (t == typeof(bool)) return false;
            if (t == typeof(DateTime)) return new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
            if (t == typeof(GroupRole)) return GroupRole.Admin;
            if (t == typeof(ReportStatusEnum)) return ReportStatusEnum.UnderReview; // the one a moderator acts on
            if (t.IsEnum) return Enum.GetValues(t).GetValue(0);
            if (t.IsPrimitive) return Convert.ChangeType(Number(name, id, depth), t);
            if (t == typeof(UserStoryInteractionStateDto))
                return UserStoryInteractionStateDto.AllFalse((int)id) with { IsFavorite = id % 2 == 0 };

            Type concrete = Concrete(t);
            if (typeof(IDictionary).IsAssignableFrom(concrete)) return Activator.CreateInstance(concrete);
            if (concrete.IsArray || (concrete != typeof(string) && typeof(IEnumerable).IsAssignableFrom(concrete)))
            {
                Type element = concrete.IsArray ? concrete.GetElementType()! : concrete.GetGenericArguments()[0];
                bool none = depth > 3 || (element.IsInterface && !element.IsGenericType); // no one type to make up
                Array items = Array.CreateInstance(element, none ? 0 : 2);
                string item = element.IsPrimitive ? "Id" : name; // a list of numbers is one of ids
                for (int i = 0; i < items.Length; i++) // a list of choices names none twice
                    items.SetValue(element.IsEnum ? Enum.GetValues(element).GetValue(i) : Of(element, item, (id * 10) + i + 1, depth + 1), i);
                return concrete.IsArray ? items : Activator.CreateInstance(concrete, items);
            }

            if (t.Namespace == "System" && !t.Name.StartsWith("ValueTuple")) return Activator.CreateInstance(t); // DateOnly and the like
            ConstructorInfo made = t.GetConstructors().MaxBy(c => c.GetParameters().Length)!;
            object value = made.Invoke([.. made.GetParameters().Select(p => Of(p.ParameterType, p.Name!, id, depth + 1))]);
            if (made.GetParameters().Length == 0)
                foreach (PropertyInfo p in t.GetProperties().Where(p => p.CanWrite))
                    p.SetValue(value, Of(p.PropertyType, p.Name, id, depth + 1));
            return value;
        }

        /// <summary>A dictionary with an entry for each id asked for.</summary>
        public static object Keyed(Type type, object?[]? args)
        {
            IDictionary answer = (IDictionary)Activator.CreateInstance(Concrete(type))!;
            foreach (int id in (args ?? []).OfType<IEnumerable<int>>().FirstOrDefault() ?? [])
                answer[id] = Of(type.GetGenericArguments()[1], "Value", id);
            return answer;
        }

        /// <summary>The first id among a call's arguments or their properties, moved on by every other number and
        /// choice asked for, such as a page or a sort: one entity's pages do not read alike either.</summary>
        public static long IdIn(MethodInfo method, object?[]? args)
        {
            List<long> asked = [];
            void add(object? value)
            {
                if (value is int or long or short or bool or Enum) asked.Add(Convert.ToInt64(value));
            }

            foreach (object? arg in (args ?? []).OrderBy(a => a is Enum or bool || a?.GetType().Name.EndsWith("Dto") == true))
            {
                add(arg);
                if (arg is IEnumerable list and not string)
                {
                    object?[] items = [.. list.Cast<object?>()];
                    foreach (object? item in items.FirstOrDefault() is Enum ? items : items.Take(1)) add(item); // choices, or ids
                }
                if (arg is null or string or IEnumerable or Enum || arg.GetType().IsPrimitive) continue;
                foreach (PropertyInfo p in arg.GetType().GetProperties().Where(p => p.Name.EndsWith("Id") || p.Name is "Page" or "Sort"))
                    add(p.GetValue(arg));
            }
            long id = asked.FirstOrDefault() + (37 * asked.Skip(1).Sum());
            // Two lists of ids, a tab's and another tab's, name different stories.
            return method.ReturnType == typeof(Task<IReadOnlyList<int>>) ? id + (100 * (1 + (method.Name.Sum(c => c) % 9))) : id;
        }

        public static Type Concrete(Type t)
        {
            if (!t.IsInterface || !t.IsGenericType) return t;
            Type[] of = t.GetGenericArguments();
            return of.Length == 2 ? typeof(Dictionary<,>).MakeGenericType(of)
                : t.Name.Contains("Set") ? typeof(HashSet<>).MakeGenericType(of)
                : typeof(List<>).MakeGenericType(of);
        }

        private static long Number(string name, long id, int depth) =>
            name is "AuthorId" or "OwnerUserId" or "CreatorId" && depth <= 1 ? Viewer
            : name.EndsWith("Id") ? id
            : name.EndsWith("Size") ? 20
            : name == "AdminCount" ? 0 // a group's page then shows its rescue panel, which reads for itself
            : name.Contains("Count") || name.StartsWith("Item", StringComparison.OrdinalIgnoreCase) || // a page's total among them, which its tuple calls item2
                name.StartsWith("Total") ? 100
            : 1;
    }
}
