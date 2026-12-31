# Error Handling Strategy

Three purposes, arbitrated deliberately: user trust & agency (did it break, whose fault, is my
work lost, what next), operator observability (every failure path reaches `logging.md`'s
contract), and blast-radius containment (a fault never costs more UI state than its own island).
On a writing site, silent draft loss is the worst failure — worse than any message.

The settled strategy (layered boundaries, the inline and toast channels, typed-only messages,
manual retry, editor draft safety, the last-resort surfaces) is `.claude/rules/layers/error-handling.md`.

## Layered error boundaries (containment)

A boundary is a `CanalaveErrorBoundary` (`SharedUI/Errors/`), placed per the layered-boundaries rule
(see `.claude/rules/layers/error-handling.md`). Placement is layered:

| Boundary | Where |
|---|---|
| Page | `MainLayout` around `@Body`, one per page type, or per address of a page marked `[NewAtEachAddress]`, so a failure that comes after its page was left for one of another type never replaces the next page |
| Chrome | around the layout's bell/messages/menu group |
| Card | `StoryDeck`, per `<StoryCard>` |
| Comments | each `<CommentSection>` consumer site |
| Section | every other part that loads for itself (`StoryPage`'s two, `StoryEditorPage`'s chapters and arcs, `HomePage`'s spotlight, `TreeSearchPage`'s manual tabs, `GroupPage`'s rescue panel). Where the page can take the part away and stay, by a move to another entity, a tab or a reload, the boundary goes with it, so it stands inside what is taken away, or carries a `@key` that names both the part and its entity: outside it, or with a key another boundary in the same place also has, it stays, and the part's late failure replaces what the page shows by then |

A page is in use before its reads are answered, and one of them can fail 100 seconds later, so a boundary
never holds, with the part that was read, something a reader may have typed or picked in meanwhile. A read
made beside such a thing, the page's own or a component's, is caught where it is made and said where what it
read would be, in an `ErrorAlert` whose `OnRetry` reads it again: `SearchPage`'s and `TreeSearchPage`'s stories
beside their filters, what `ExploreTab` and `DeepDiveTab` read as they open, `HomePage`'s poll, `MyListsPage`'s
lists below a new list's name, `FanonAxisPage`'s names below their search box, the comments and the
recommendations above their box.

So is a read that a press makes, a page turn, a filter, a search or a tick: it leaves the page as it was, with the
page and the filter that came in and what was typed, and says so at the control that was pressed. That control holds
a `ReadFailure` (`SharedUI/Errors/`), whose `CatchAsync` runs the read and whose `Shown` takes the message away once
other rows are there. A pager, `ResultsFilterPanel` and `TreeSearchControls` hold their own, so a host lets the
failure of their `OnPageChanged`, `OnSearch` or `OnApply` through, after it has put back what it asked for beside what
it still shows and called `StateHasChanged`, which Blazor does not do for a handler that throws. Until the answer is
there the host keeps what it showed, with its pager on the page asked for, or the press looks lost, and turns no page
of a list that a filter on its way replaces; where it shows nothing yet, the failure is said once, where that would
be, as above. A press that reads nothing, as the second of two, returns before `CatchAsync`, which would take it for
a later read and hide the first one's failure.
`UncaughtRefusalTests` of the unit tests finds a handler whose read nothing catches, not a host that has already
dropped its rows or kept the page or the filter that failed.

Boundaries are the last resort for the *unexpected*, never the channel for an expected refusal; a
refusal whose row moved under a list page, and one raised in a child panel whose visibility the host
page decides, each have their own handling (see `.claude/rules/layers/error-handling.md`).

A refusal that says something else the page read is no longer so has that read again too, or the page
offers and is refused the same thing on every click (`ChapterEditorPage`, whose version's rating is
judged by the story's). What the page itself is about is gone: it says so in place, with the refusal,
never by `NotFound()`, which takes the refusal away (`CustomListPage`). A part that writes for itself and
cannot tell whether it is its own row that is gone or what the page is about raises `OnStale`; the page reads its
subject again and hands `Gone` back, on which the part offers nothing and gives back what is typed in it
(`CommentSection` and `RecommendationSection`, which the page therefore leaves where they stand, as it does its
`ReportDialog`). Two answers can cross, so nothing sets such a flag back but a load. An editor says it in the save
button's place (`EditorFormViewModel.Gone`). What such a reload does with what is typed: `DEFAULTS.md` DF-0039.

Boundaries do NOT catch background-`Task` continuations or exceptions thrown outside their subtree;
the `#blazor-error-ui` bar remains the true last resort (see `.claude/rules/layers/error-handling.md`).

## Feedback channels (hybrid)

Which failure goes inline and which may toast is the rule in `.claude/rules/layers/error-handling.md`.

- **Inline** (`InlineAlert`, `SharedUI/Errors/`) — rendered next to what it's about. All forms use
  it instead of hand-rolled danger divs. An editor that stays on its page once its save was accepted
  says so below its button, with a link to what was saved as readers see it (`SavedNotice`). It never loads that
  page anew, which says nothing and takes away what is typed beside the form (`SavedInPlaceTests` finds
  both); what others may have changed meanwhile it reads again itself (`StoryEditorPage`'s status and its links'
  reviews, and whether the story or the post was taken down, which then has no link).
- **Toast** (`IToastService`, `SharedUI/Toasts/`) — only for events with no inline home (e.g.
  "draft restored"). Never for validation errors, never for anything requiring a decision.

## Exception-message discipline

`ExceptionPresenter` (`Core/Errors/`) is the single mapper (the rule it carries:
`.claude/rules/layers/error-handling.md`). BCL messages (`UnauthorizedAccessException`,
`KeyNotFoundException`) are dev text — never show them. Raw `ex.Message` in UI is a defect. Catch
sites follow `logging.md` "No silent catches": typed→translate (no log needed); unexpected→log
`Error` with IDs, show the generic message.

## Editor draft safety

Long-form editors back up their draft with `DraftAutosave` (`SharedUI/Drafts/`); a successful
submit clears the form's own backup (the rule, and why it is device-local: `.claude/rules/layers/error-handling.md`).
It stands in its form's `SaveHold`.
A stored draft on offer leaves the device only once it is restored or discarded. An action that leads away
from the form without saving it asks `KeepAsync` before it stores anything, and where that answers false it does
nothing and says so (`ChapterEditorPage`'s `+ Add alternate version`).
An editor without a draft has its tab keep the text (`EditorView.KeepAs`), and so has a plain box of several lines, by the
`KeptBox` around it (what the host of either owes the tab, and why: `DEFAULTS.md`). Such a text holds its page at an
action that leads away from it (when, what the page does then, and why: `DEFAULTS.md`; the shape:
`MessagesPage.LeaveConversationAsync`).
A form of several fields without a draft asks before another one takes its place where what was changed in it would go
(when, and why: `DEFAULTS.md`; the shapes: `PollEditorForm.MakeWayAsync`, to which its page hands what opens the other, and
`StoryChapterImport.ReplaceReviewAsync` for a pick, which shows the old choice again where the answer is no).
A draft holds all that its form holds, the choices as well as the texts, and a restore puts all of it back, whatever
a draft restored before has left in the form (`RestoredDraftTests` holds each editor to both). A restore names
what can no longer be brought back, such as a tag deleted since (`OnRestore` answers with it, which no test asks
of a new editor). What the page itself changes in the form is no change of the user's: the page tells the backup
with `DraftAutosave.Rebase`.
Drafts are the user's own unsaved input on their own device — not server state; no sanitization
concern until submit (sanitize-on-save unchanged).

## A call the browser never answers

On a circuit a call to the browser can be lost, and Blazor drops the cancellation it then ends as (why, and
why no such call takes a `CancellationToken`: `BrowserCalls`, `SharedUI/BrowserCalls/`). So a component
calls `IJSRuntime` straight only for what may be let go when lost, a call that would do harm made twice or
that only ends what is being left; `BrowserCallTests` of the unit tests lists those as `LetGoWhenLost` and
finds any other. A read or a load a press asks for is one try, `InvokeOnceAsync`, whose `TimeoutException`
the press says like any other failure, an editor's through `EditorView.TryGetHtmlAsync` where the handler
catches nothing itself, which hands the text to its `giveBack` where the editor has left the page meanwhile.
What a page starts in the browser, and what `DeviceStore` reads and keeps, is made
again until it is answered, `InvokeUntilAnsweredAsync`, so its script has to stand being called twice, and
the page shows what it has before it awaits one.

## A field's change the circuit never hears

An event is lost with the connection too, and Blazor does not send it again, while the field goes on showing
what was typed or picked. So a field's last change is sent again once the connection is back, wherever the
field is (`LostChanges`, `SharedUI/Layout/`). It can reach its handler twice that way, and stands for the
changes before it: a field's `@onchange` or `@oninput` goes by what the event says the field shows, and never
turns over what the page holds. `OnOffButtonTests` of the unit tests finds a tick box whose handler is not
given the event. A control whose change is itself the save, as a notification setting's tick box or the profile
picture's picker, carries `data-stores-at-once` and is not sent again, since a user's operation is made again by
hand alone (`.claude/rules/layers/error-handling.md`); nothing finds a new one without it. It is put back to what
that attribute says instead, and a toast says so. The attribute is drawn from the same value as the control: a tick
box's `bool` by `ToString()`, a list's value, `""` where nothing is picked since `null` leaves the attribute out, and
bare on a file picker, which is disabled while its file is on its way.

What goes with a circuit that is gone by the time its connection is back, or with a page that the browser throws out of a
hidden tab, `LostChanges` gives back on the next page (what, and why: `DEFAULTS.md`). An editor or a `<textarea>` that
stands within a long form and is not in its draft, as a poll's description in a post's editor, stands in a `SaveHold` of
its own form's: in the long form's it would count as kept, and be lost without a word. Nothing finds one that does not.

## The API error envelope

Every `/api/*` failure — read or write, expected or not — is a bodied `ProblemDetails`, and every
client service reconstructs the contract's typed exception from it. `NavigationManager.NotFound()`
covers the 404-document case; this section covers the JSON API surface only.

**The `/Error` HTML path** (`UseExceptionHandler("/Error")`, non-Development only —
`Server/Components/Error.razor`). Two facts worth stating explicitly because they read as surprising
from the code alone: (1) **`/Error` is wrapped in the real `SharedUI.MainLayout`** — full nav
chrome, no bare canvas — even though Error.razor carries no `@layout` directive and the Server
assembly is excluded from `Routes.razor`'s Router `AppAssembly`/`AdditionalAssemblies`. That
exclusion governs client-side SPA-navigation matching only; a page reached via ASP.NET's own
static-SSR endpoint routing (which does include Server, since it's `App`'s own assembly) still
gets `AuthorizeRouteView`'s `DefaultLayout="typeof(MainLayout)"` as its ambient default. Do not
add an explicit `@layout` to Error.razor to "fix" this — it already has one, and adding a second
chrome header duplicates the site wordmark. (2) **The wire status code is already 500**, not 200 —
`ExceptionHandlerMiddleware` sets it before re-executing to `/Error`, so no `OnInitialized`
status-code re-assert (the pattern `StatusCodePage.razor` uses for the *status-code* re-execute
path, a different middleware) is needed here.

**Server side.** Every write **and** read handler that calls a service capable of throwing a typed
exception wraps in `EndpointHelpers.ExecuteAsync` (a write whose service returns nothing in
`EndpointHelpers.NoContentAsync`, which delegates to it) — the single copy of the status mapping. Reads
throw the same typed exceptions writes do: an unwrapped read endpoint turns a legitimate
400/403/404 into a 500. Every API error status is a **bodied** `Results.Problem`, never a bare
`Results.NotFound()`/`Results.StatusCode(...)` — see `layer5-wasm.md` §"The Error-Translation
Contract" for the full table and the binary/asset exemption list (image/export downloads: GET-only,
no JSON contract to protect).

**Client side.** `ClientHttpHelpers` translates the 4xx answers: `ThrowIfWriteFailedAsync`
covers writes, `ThrowIfReadFailedAsync` covers reads with no per-feature validation type. A 401,
the 5xx envelope and a request over the time limit are translated once for every request, plain reads
included, by `ServerFaultHandler` in the client's `HttpClient`, which has no time limit of its own
(why: the handler's doc comment). A validation 400 also carries an **`errors`** extension — the
exception's whole error list — and the client rebuilds the feature's exception from it, so a form
shows the same bullets on WASM as on the circuit (`layer5-wasm.md` §"The Error-Translation Contract"
has the tolerant read and the factory shape). These exception types complete the table:

| Status | Exception | Note |
|---|---|---|
| 401 | `SessionExpiredException` | The cookie handler's 401 *and* a service's `InvalidOperationException`→401 arm both reconstruct as this — a **session** signal, not an authorization denial (403 stays `UnauthorizedAccessException`; see `identity-and-authorization.md`). |
| 5xx (unhandled) | `ServerFaultException(string? traceId)` | Thrown by `ServerFaultHandler` when the body carries the envelope's `traceId`; carries the **server's** trace id so the id a user reports is the id of the request that actually failed, correct under both InteractiveServer and the WASM hop (`Activity.Current` is null in WASM — the client has no OpenTelemetry). |
| none in time | `TimeoutException` | Thrown by `ServerFaultHandler` when the answer, body included, is not in within its `Limit`. Unexpected like a lost connection: the generic message, logged at `Error`. |
| none at all, to a create | `UnansweredCreateException` | Thrown by `ServerFaultHandler` when a create (`ClientHttpHelpers.PostCreateAsync`) got no answer of the server's, for whatever cause: it may have been stored, so nothing says that it failed. |

**A create whose answer was lost** is never told as failed, and sent again unchanged from its page it is not stored
twice. A client service sends what makes something by `PostCreateAsync` or `PostCreateAsJsonAsync`, never by a plain POST
(`CreatePostTests` of the unit tests finds one); the handler and `CreateOnceMiddleware` do the rest, and the page shows
the exception's message like any other. Once the page has changed or deleted what the first one made, one sent after that
is a create of its own; a new create whose thing its page can change, and a new change of what one makes, let the handler
see that by the default on the id both carry (`DEFAULTS.md`). What a page puts before that message, and the title over it, go by the default on
a create that got no answer (`DEFAULTS.md`): `ExceptionPresenter.WasNot(ex, "saved")`, not "was not saved".

**Channel per failure kind** (extends "Feedback channels" above): validation → `InlineAlert`;
permission (403) / not-found (404) → `InlineAlert`; session-expired (401) → `InlineAlert` +
an inline **Sign in** affordance (`SharedUI/Errors/ErrorAlert.razor`; the user stays on the page so
`DraftAutosave` keeps unsaved work, unlike a hard redirect); unexpected/5xx → `ExceptionPresenter`'s
generic message with the server trace id, boundary-caught if it escapes a component catch site.
Toast is never any of the above. `ErrorAlert` is the presentation counterpart to
`ExceptionPresenter`; the catch site sets its `ShowSignIn` from `ex is SessionExpiredException`.

**Every inline error surface that can show a caught exception is an `ErrorAlert`.** These rules
keep its Sign-in link honest:
- **The flag travels with the message.** Whatever sets the message sets the flag in the same
  statement block. That includes a fixed early-return string such as "A reason is required.", which
  sets the flag to `false`; a stale `true` would offer Sign in beside a validation message. A
  component that shows either a local string or a parent's error shows the parent's flag only while
  the parent's message is the one on screen (`AccountActionPanel`).
- **Editor forms keep the server error on their view model.** The form view models derive from
  `EditorFormViewModel` (`SharedUI/Errors/`). Pages call `ShowServerError(ex)`, which replaces the
  list and sets the flag, and `ClearServerErrors()`; they never write the list and the flag
  separately. A handler's failure replaces the previous one's messages; it never appends to them.
- **A dialog's own load is a catch site too** (see `.claude/rules/layers/error-handling.md`).
- **A refusal is never a toast.** A page's own operations (join, leave, add or remove a story)
  show their refusal in an `ErrorAlert` beside the controls that caused it, and log an unexpected
  failure at `Error` like any other catch site (`GroupPage`).
- **An editor's Cancel takes the message of its own refused save away, and no other action's.** Opening
  the editor anew takes it away too, also one that came after the Cancel, but for one told in a
  `NoticeDialog`, which stays until it is closed. Where the message shows
  outside the editor, the component therefore tells it from the others: in a place of its own
  (`CommentSection`) or by what was refused (`SavedTagSelectionLoadFlyoutInner`). `CancelledEditorTests`
  of the unit tests finds a Cancel that clears no message, not one that clears another's, nor an editor
  opened under an old one.

**Logging note:** `ServerFaultException` is deliberately **not** user-facing
(`ExceptionPresenter.IsUserFacing` excludes it — it's the generic-message path) but must not be
logged at `Error` again at the client catch site: the failure was already logged at `Error`
server-side when the envelope was produced; the client only re-presents the trace id.
`CatchSiteLogging`'s `LogUnexpected` and `CanalaveErrorBoundary` are the two gates that skip it. A
site that degrades and continues still logs its `Warning` (`logging.md`).
