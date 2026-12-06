# ToDoAppMongoDb — Design

Task planner / to-do list with flexible categories. Blazor (.NET 11) + MongoDB 8.

Requirements (from assignment):

| # | Requirement | Where covered |
|---|-------------|---------------|
| R1 | Add / edit / delete tasks | §5 repository, §7 pages `TaskEdit`, `Tasks` |
| R2 | Different fields depending on task type (deadline, priority, project…) | §3 data model (polymorphic documents + custom fields) |
| R3 | Search & filter by category, priority, date | §5.2 `TaskQuery` → `FilterDefinition`, §4 indexes |
| R4 | Simple aggregations: tasks per project, average priority, … | §6 aggregation pipelines, page `Stats` |
| R5 | Web app (SPA or SSR) | Blazor Web App, Interactive Server (already scaffolded) |
| S1 | Single `tasks` collection, flexible documents | §3 |
| S2 | Aggregation pipelines with `$match` / `$group` / `$sort` | §6 |

---

## 1. Infrastructure

### 1.1 MongoDB container (done)

> **Superseded by §12 / §14** — the single container was replaced by a sharded cluster (router still on `localhost:27018`, no credentials). The text below describes the original setup.

`docker-compose.yml` in solution root:

- image `mongo:8.0` (pinned major — reproducible, `$dateTrunc`, `$setWindowFields` available)
- container `todoapp-mongo`, host port **27018** → 27017 (27017 is taken by the old `mongo_tut1` container)
- root user `todo` / `todo_dev_pw` (dev only), named volume `todoapp-mongo-data` (data survives `docker compose down`; `down -v` wipes it)
- healthcheck via `mongosh ping`

```
docker compose up -d          # start
docker compose down           # stop, keep data
docker compose down -v        # stop + wipe data
docker exec -it todoapp-mongo mongosh -u todo -p todo_dev_pw   # shell
```

Connection string (in `appsettings.Development.json`):

```
mongodb://todo:todo_dev_pw@localhost:27018/?authSource=admin
```

Recommendation: never put the connection string in `appsettings.json` (committed, used in prod). Dev value lives in `appsettings.Development.json` or `dotnet user-secrets`; prod via env var `Mongo__ConnectionString`.

### 1.2 Packages

| Package | Why |
|---------|-----|
| `MongoDB.Driver` 3.x | Official driver. Typed filters, LINQ, fluent aggregation, polymorphic serialization. |
| `Microsoft.AspNetCore.Components.QuickGrid` (optional) | Sortable/pageable table with server-side `ItemsProvider`. Plain Bootstrap table is fine too. |
| Tests: `xunit`, `Testcontainers.MongoDb` (optional) | Integration tests for repository + pipelines against a throwaway Mongo. |

**Not** using the EF Core MongoDB provider: it does not support aggregation pipelines well, polymorphism is limited and it hides exactly the MongoDB features the assignment grades. Raw driver is the right tool here.

---

## 2. Architecture

Rendering mode stays **Interactive Server** (global, already set in `App.razor`).

Why:
- Components run on the server → inject the repository directly, no REST API layer, no DTO duplication, no CORS/auth plumbing.
- Live filtering (type in box → results update) without writing JS.
- Mongo credentials never leave the server.

Trade-off: needs a SignalR connection per user; irrelevant for this scope. WASM/SPA would require an extra Web API project — more code, zero grading benefit.

```
Browser ⇄ SignalR ⇄ Razor components ──► ITaskRepository ──► IMongoCollection<TaskItem>
                                     └─► IStatsService   ──► aggregation pipelines
```

### 2.1 Folder layout (single project — enough for this size)

```
ToDoAppMongoDb/
  Domain/
    TaskItem.cs              abstract base + derived types (§3)
    TaskStatus.cs, TaskType.cs
    ChecklistItem.cs
  Data/
    MongoOptions.cs          ConnectionString, Database, TasksCollection
    MongoMappings.cs         discriminator convention, enum-as-string, camelCase
    MongoServiceCollectionExtensions.cs   AddMongo(builder.Configuration)
    DatabaseSetup.cs         IHostedService: runs TaskIndexes + SeedData on startup (see §14)
    TaskIndexes.cs           the list of all collection indexes
  Services/
    ITaskRepository.cs / TaskRepository.cs
    TaskQuery.cs             filter + sort + paging object
    IStatsService.cs / StatsService.cs
    Stats/*.cs               result records (ProjectStats, CategoryStats, …)
  Components/
    Pages/
      Tasks.razor            /           list + filter bar
      TaskEdit.razor         /tasks/new, /tasks/{id}
      Stats.razor            /stats
    Shared/
      TaskFilterBar.razor
      TaskTypeFields.razor   renders fields for the selected type
      CustomFieldsEditor.razor
      CategoryInput.razor    tag-style input with autocomplete (distinct categories)
      PriorityBadge.razor, StatusBadge.razor
      ConfirmDialog.razor
    Models/
      TaskFormModel.cs       flat, editable view model + validation (§7.3)
```

Delete template pages `Counter.razor`, `Weather.razor`; update `NavMenu.razor` → Tasks / New task / Stats.

### 2.2 DI registration

```csharp
builder.Services.Configure<MongoOptions>(builder.Configuration.GetSection("Mongo"));
MongoMappings.Register();                                   // once, BEFORE first client use
builder.Services.AddSingleton<IMongoClient>(sp => new MongoClient(opts.ConnectionString));
builder.Services.AddSingleton(sp => client.GetDatabase(opts.Database));
builder.Services.AddSingleton(sp => db.GetCollection<TaskItem>(opts.TasksCollection));
builder.Services.AddScoped<ITaskRepository, TaskRepository>();
builder.Services.AddScoped<IStatsService, StatsService>();
builder.Services.AddHostedService<DatabaseSetup>();
```

- `MongoClient` **must be singleton** — it owns the connection pool and is thread-safe. Same for `IMongoDatabase` / `IMongoCollection<T>`.
- Repositories are stateless; scoped is just convention (one per circuit).

---

## 3. Data model — the core design decision

### 3.1 Options considered

| Option | Description | Pros | Cons |
|--------|-------------|------|------|
| A. Flat class, nullable fields | one `TaskItem`, optional props + `[BsonIgnoreIfNull]` | trivial binding | "type" is just a flag; no real polymorphism; class grows with every type |
| B. Fully dynamic `BsonDocument` | no C# model | max flexibility | no type safety, all UI/validation hand-written, error-prone |
| **C. Hybrid (recommended)** | class hierarchy with discriminator for **known** types + `custom` sub-document for **user-defined** fields | typed queries, Mongo-native polymorphism (`OfType<T>()`), still schemaless where it matters | needs a flat form model for editing (cheap, see §7.3) |

Option C shows both flavours of MongoDB flexibility the assignment asks for:
1. **Structural**: different document shapes per type in one collection.
2. **Ad-hoc**: arbitrary key/value fields the user adds at runtime (e.g. `location: "Office"`, `estimatedHours: 4`).

### 3.2 Task types

| Type (`type` value) | Extra fields | Use case |
|---------------------|--------------|----------|
| `simple` | — | quick note-style task |
| `deadline` | `dueDate`, `priority` (1–5), `reminderAt?` | "pay bill by Friday" |
| `project` | `project`, `priority`, `dueDate?`, `estimatedHours?` | work item belonging to a project |
| `checklist` | `items: [{ text, done }]` | shopping list, packing list (embedded array) |

`priority` is deliberately **not** on every type. `$avg` ignores missing fields → "average priority" is computed only over tasks that have one. Good talking point in the defense.

### 3.3 Common fields (base class)

| Field | BSON type | Notes |
|-------|-----------|-------|
| `_id` | ObjectId | `[BsonId, BsonRepresentation(ObjectId)] string Id` — string in C#, ObjectId in DB |
| `type` | string | discriminator |
| `title` | string | required, ≤ 200 |
| `description` | string? | omitted if null |
| `status` | string | `todo` / `inProgress` / `done` (enum stored as string → readable, safe to reorder enum) |
| `categories` | string[] | free-form tags, normalized lowercase+trim; multikey index |
| `custom` | array of `{k, v}` | user-defined fields, `Dictionary<string, string>` stored with the **attribute pattern** (`DictionaryRepresentation.ArrayOfDocuments`) — see §3.7 |
| `createdAt`, `updatedAt` | Date (UTC) | set by repository, not UI |
| `completedAt` | Date? | set when status → done, cleared otherwise (enables "completed per week") |
| `version` | int | optimistic concurrency (§5.3) |

### 3.4 Example documents

```json
{ "_id": ObjectId("..."), "type": "simple", "title": "Call mom and explain what I do for a living (again)",
  "status": "todo", "categories": ["home"], "createdAt": ISODate("2026-12-05T10:00:00Z"), "version": 1 }

{ "_id": ObjectId("..."), "type": "deadline", "title": "Pay electricity bill (the GPU says thanks)",
  "status": "todo", "categories": ["home", "finance"],
  "dueDate": ISODate("2026-12-10T00:00:00Z"), "priority": 4, "version": 1 }

{ "_id": ObjectId("..."), "type": "project", "title": "Make stats page look like we know what we're doing",
  "status": "inProgress", "categories": ["work", "university"],
  "project": "Yet Another To-Do App", "priority": 3, "estimatedHours": 6,
  "custom": [ { "k": "reviewer", "v": "the intern who knows CSS" }, { "k": "branch", "v": "feature/stats-please-work" } ], "version": 3 }

{ "_id": ObjectId("..."), "type": "checklist", "title": "Groceries for crunch week",
  "status": "todo", "categories": ["shopping"],
  "items": [ { "text": "coffee", "done": true }, { "text": "more coffee", "done": false } ], "version": 2 }
```

### 3.5 C# mapping

```csharp
[BsonDiscriminator(RootClass = false)]
[BsonKnownTypes(typeof(SimpleTask), typeof(DeadlineTask), typeof(ProjectTask), typeof(ChecklistTask))]
public abstract class TaskItem { ... }

[BsonDiscriminator("deadline")] public sealed class DeadlineTask : TaskItem { public DateTime DueDate; public int Priority; ... }
```

`MongoMappings.Register()`:
- `BsonSerializer.RegisterDiscriminatorConvention(typeof(TaskItem), new ScalarDiscriminatorConvention("type"))` → field is `type: "deadline"` instead of default `_t`. Scalar (not hierarchical) because the hierarchy is one level deep.
- `ConventionPack { CamelCaseElementNameConvention, EnumRepresentationConvention(BsonType.String), IgnoreIfNullConvention(true), IgnoreExtraElementsConvention(true) }` registered with filter `t => t.Namespace == "ToDoAppMongoDb.Domain"`.
  - `IgnoreExtraElements` = old/foreign fields don't crash deserialization → schema can evolve.
- Dates: `DateTime` with `Kind = Utc`; convert to local only in UI.

Query by type: `collection.OfType<DeadlineTask>()` or filter `type == "deadline"`.

### 3.7 Custom fields — attribute pattern

Originally `custom: { reviewer: "Dr. Nowak" }`. Changed to `custom: [ { k: "reviewer", v: "Dr. Nowak" } ]` because:
- a text index (or any index) needs fixed paths; arbitrary key names (`custom.reviewer`, `custom.ticket`, …) can't be indexed up front, `custom.k` / `custom.v` can;
- full-text search must cover custom field **names and values**;
- key/value filter = `{ custom: { $elemMatch: { k: "ticket", v: /^ops-1$/i } } }` (k and v must match on the *same* element), backed by index `{ custom.k: 1, custom.v: 1 }`.

C# model is unchanged (`Dictionary<string,string>`); only `[BsonDictionaryOptions(DictionaryRepresentation.ArrayOfDocuments)]` was added.
(A one-off startup migration converted the old object form with `$objectToArray`; it was removed once the old
standalone databases were deleted. Gotcha worth remembering: such a migration must select old documents with
`{ $expr: { $eq: [ { $type: "$custom" }, "object" ] } }` — the query operator `{ custom: { $type: "object" } }` also
matches arrays *containing* objects, i.e. already-migrated documents.)

### 3.6 Categories — decision

Recommended: **free-form string array on the task** (`categories: [...]`), no separate collection.
- "Flexible categories" = user just types new ones; nothing to create first.
- Category list for autocomplete/filter = `collection.Distinct("categories", {})` (cheap with index).
- Rename category = `UpdateMany({categories: "old"}, {$set: {"categories.$": "new"}})`.

Optional extension: `categories` collection `{ _id: "work", color: "#3b82f6" }` purely for colours/metadata. Skip unless time allows.

---

## 4. Indexes

Defined in `Data/TaskIndexes.cs`, created on startup by `DatabaseSetup` (`CreateManyAsync` — no-op if they exist). Current list (all prefixed with `visibility`, the shard key prefix): see §12.3 and §14.

| Index | Serves |
|-------|--------|
| `{ status: 1, dueDate: 1 }` | default list ("open tasks by due date"), overdue query |
| `{ categories: 1 }` (multikey) | filter by category, `Distinct` |
| `{ project: 1 }` partial `{ project: { $exists: true } }` | per-project filter + aggregation `$match` |
| `{ priority: -1 }` partial `{ priority: { $exists: true } }` | filter/sort by priority |
| `{ type: 1 }` | type filter / `OfType<T>()` |
| `{ custom.k: 1, custom.v: 1 }` | custom field filter (`$elemMatch`) |
| text `text_search` on `title` (w 10), `categories` (w 5), `custom.k` (w 3), `custom.v` (w 3), `description` (w 1), default_language `none` | full-text search box — matches title, description, categories, custom field names and values |

Only one text index per collection is allowed, so `CreateIndexesAsync` drops any older text index with a different name before creating `text_search`.
`default_language: "none"` → no English stemming/stop-words (app content is Polish/mixed). Alternative for partial-word matches: escaped case-insensitive `$regex` on `title` (no index use, fine for small data). Recommendation: text index for the search box, mention regex as fallback.

---

## 5. Repository / services

### 5.1 `ITaskRepository`

```csharp
Task<PagedResult<TaskItem>> SearchAsync(TaskQuery q, CancellationToken ct = default);
Task<TaskItem?> GetAsync(string id, CancellationToken ct = default);
Task<string> CreateAsync(TaskItem task, CancellationToken ct = default);
Task UpdateAsync(TaskItem task, CancellationToken ct = default);   // throws ConcurrencyException
Task DeleteAsync(string id, CancellationToken ct = default);
Task SetStatusAsync(string id, TaskStatus status, CancellationToken ct = default);   // quick toggle from list
Task ToggleChecklistItemAsync(string id, int index, bool done, CancellationToken ct = default);   // $set items.{i}.done
Task<IReadOnlyList<string>> GetCategoriesAsync(CancellationToken ct = default);   // Distinct
Task<IReadOnlyList<string>> GetProjectsAsync(CancellationToken ct = default);     // Distinct
```

### 5.2 `TaskQuery` → filter

```csharp
public sealed record TaskQuery(
    string? Text, TaskType? Type, TaskStatus? Status,
    IReadOnlyList<string>? Categories, bool MatchAllCategories,
    int? MinPriority, int? MaxPriority,
    DateTime? DueFrom, DateTime? DueTo, bool OverdueOnly,
    string? Project, string? CustomKey, string? CustomValue,
    TaskSort Sort = TaskSort.DueDateAsc, int Page = 1, int PageSize = 20);
```

Build with `Builders<TaskItem>.Filter`, start from `Empty`, `&=` each present criterion:

| Criterion | Filter |
|-----------|--------|
| Text | `Filter.Text(q.Text)` |
| Type | `Eq("type", "deadline")` |
| Categories any / all | `AnyIn(x => x.Categories, cats)` / `All(x => x.Categories, cats)` |
| Priority range | `Gte("priority", min) & Lte("priority", max)` — tasks without priority naturally excluded |
| Due range | `Gte("dueDate", from) & Lt("dueDate", to)` |
| Overdue | `Lt("dueDate", now) & Ne("status", "done")` |
| Custom field | `{ custom: { $elemMatch: { k: key [, v: /^value$/i] } } }` — key validated (`^[A-Za-z0-9_]{1,50}$`), value regex-escaped |

Type-specific fields (`priority`, `dueDate`, `project`) are not on the base class → use string field names (`"priority"`) in filters. Keep them as `const string` in one `Fields` class.

Paging: `Find(filter).Sort(sort).Skip((p-1)*size).Limit(size)` + `CountDocumentsAsync(filter)` run in parallel (`Task.WhenAll`). Sorting by `dueDate` puts docs without it first in asc order — when sorting by due date add `Exists("dueDate")` or accept it; recommendation: sort by `dueDate` then `createdAt`, document the behaviour.

### 5.3 Create / update semantics

- Create: repository sets `CreatedAt = UpdatedAt = UtcNow`, `Version = 1`, normalizes categories (trim, lowercase, distinct).
- Update: **`ReplaceOneAsync(filter: { _id, version: old }, replacement with version+1)`**. `MatchedCount == 0` → `ConcurrencyException` → UI shows "task was changed by someone else, reload". Replace (not `$set`) is correct because the type may change on edit (deadline → project changes the document shape entirely).
- `completedAt` maintained on status transitions.
- Delete: hard delete. (Soft delete `deletedAt` = optional; adds a filter to every query — not worth it here.)

### 5.4 Errors

- Invalid ObjectId in URL (`/tasks/garbage`) → `ObjectId.TryParse` → NotFound page, not exception.
- Mongo down → `DatabaseSetup` logs and app shows friendly error; `serverSelectionTimeout` lowered to ~5 s in connection settings so the UI doesn't hang 30 s.

---

## 6. Aggregations (`IStatsService`, page `/stats`)

All via `collection.Aggregate()` fluent API where it's clean; `BsonDocument` stages where typed API gets awkward (`$facet`, `$dateTrunc`). Results map to `record` DTOs.

### 6.1 Tasks per project (R4 "liczba zadań w projekcie")

```js
[ { $match: { type: "project" } },
  { $group: { _id: "$project",
              total: { $sum: 1 },
              done:  { $sum: { $cond: [ { $eq: ["$status", "done"] }, 1, 0 ] } },
              avgPriority: { $avg: "$priority" },
              hours: { $sum: "$estimatedHours" } } },
  { $sort: { total: -1 } } ]
```
→ `ProjectStats(Project, Total, Done, AvgPriority, Hours)`; UI shows progress bar `done/total`.

### 6.2 Average priority (R4 "średni priorytet") — overall and per category

```js
[ { $match: { priority: { $exists: true } } },
  { $unwind: "$categories" },
  { $group: { _id: "$categories", avgPriority: { $avg: "$priority" }, count: { $sum: 1 } } },
  { $sort: { avgPriority: -1 } } ]
```
Overall avg = same without `$unwind`, `_id: null`. `$unwind` is the key teaching point: a task in 2 categories counts in both.

### 6.3 Dashboard counters — one round trip with `$facet`

```js
[ { $facet: {
    byStatus: [ { $group: { _id: "$status", n: { $sum: 1 } } } ],
    byType:   [ { $group: { _id: "$type",   n: { $sum: 1 } } } ],
    overdue:  [ { $match: { dueDate: { $lt: now }, status: { $ne: "done" } } }, { $count: "n" } ],
    dueThisWeek: [ { $match: { dueDate: { $gte: now, $lt: now+7d }, status: { $ne: "done" } } }, { $count: "n" } ]
} } ]
```

### 6.4 Completed per week (trend)

```js
[ { $match: { completedAt: { $gte: now-8weeks } } },
  { $group: { _id: { $dateTrunc: { date: "$completedAt", unit: "week", startOfWeek: "monday" } }, n: { $sum: 1 } } },
  { $sort: { _id: 1 } } ]
```

### 6.5 Checklist progress (embedded arrays)

```js
[ { $match: { type: "checklist" } },
  { $project: { title: 1,
      total: { $size: "$items" },
      done:  { $size: { $filter: { input: "$items", cond: "$$this.done" } } } } } ]
```

### 6.6 Category usage (for tag cloud / filter dropdown counts)

```js
[ { $unwind: "$categories" }, { $sortByCount: "$categories" } ]
```

Stats page rendering: Bootstrap cards for counters, tables + `progress` bars for per-project/category. No JS chart library needed (keeps Interactive Server pure C#). If charts wanted: inline SVG bar chart component, ~40 lines.

---

## 7. UI

### 7.1 Pages

**`/` Tasks**
- Filter bar (collapsible): search text (debounced 300 ms), type, status, category multi-select (from `GetCategoriesAsync`, any/all toggle), priority min–max, due from–to, "overdue only", project, custom key/value.
- Filter state mirrored to **query string** (`[SupplyParameterFromQuery]`) → filtered views are bookmarkable and survive refresh.
- Table/cards: title, type badge, status (click to cycle), categories chips, priority badge, due date (red if overdue), checklist `2/5`.
- Row actions: edit, delete (confirm dialog).
- Paging.

**`/tasks/new`, `/tasks/{id}` TaskEdit**
- Type selector at top → `TaskTypeFields` swaps type-specific inputs.
- Common fields, `CategoryInput` (chips + datalist autocomplete), `CustomFieldsEditor` (add/remove key-value rows).
- Checklist: add/remove/reorder items.
- Save → back to list; concurrency conflict → alert with reload button.

**`/stats` Stats** — §6 sections.

### 7.2 Component rules
- Inject `ITaskRepository` directly into pages; no business logic in `.razor`, only calls.
- Use `CancellationToken` from a `CancellationTokenSource` per filter change (cancel previous search when typing).
- Avoid prerender double-fetch: either disable prerender (`InteractiveServerRenderMode(prerender: false)`) or use `PersistentComponentState`. Recommendation: disable prerender globally — simplest, no SEO need.

### 7.3 Form model (why it exists)

`EditForm` binds to one object; the domain is polymorphic. `TaskFormModel` is a **flat** class with all possible fields + `Type`, `DataAnnotations` for common rules and `IValidatableObject` for type-conditional ones (deadline ⇒ `DueDate` required; project ⇒ `Project` required; priority 1–5).
- `TaskFormModel.FromDomain(TaskItem)` and `ToDomain()` (switch on `Type` → creates the right subclass, drops irrelevant fields).
- Changing type in the form keeps entered values in the model; only `ToDomain()` decides what gets persisted.

---

## 8. Seed data & demo

`DatabaseSetup` (Development, or `Mongo:SeedDemoData=true`): if `tasks` empty → insert ~25 tasks across all 4 types, 3 projects, ~6 categories, mixed statuses/priorities, some overdue, some completed in past weeks (so every stats section has data on first run).

Also add `scripts/queries.js` with the raw pipelines from §6 — handy to run in `mongosh` during the project defense to show the pipelines independent of C#.

---

## 9. Testing (recommended, optional)

`ToDoAppMongoDb.Tests` (xUnit) + `Testcontainers.MongoDb`:
- round-trip each task type (serialization + discriminator)
- `SearchAsync` per filter criterion
- each stats pipeline on a fixed dataset → exact expected numbers
- concurrency conflict on stale `version`

---

## 10. Implementation order

1. Packages, `MongoOptions`, `MongoMappings`, DI, connection string → app boots and pings Mongo.
2. Domain classes + `DatabaseSetup` (indexes + seed). Verify docs in `mongosh`.
3. `TaskRepository` CRUD + `TaskQuery` filters.
4. `Tasks.razor` list + filter bar; `TaskEdit.razor` with `TaskFormModel`, type fields, categories, custom fields.
5. `StatsService` pipelines + `Stats.razor`.
6. Nav cleanup, polish (badges, overdue highlighting, empty states), `scripts/queries.js`.
7. Tests (if time).

## 11. Open decisions (defaults chosen, change if you disagree)

| Decision | Default |
|----------|---------|
| Categories storage | string array on task, no separate collection |
| Search | `$text` index (`default_language: none`) |
| Delete | hard delete |
| Prerender | off |
| Grid | plain Bootstrap table (QuickGrid optional) |
| Priority scale | int 1 (low) – 5 (critical) |
| Auth / multi-user | none (out of scope) |

---

## 12. Distributed deployment: private tasks on their own shard

Private tasks must live on a separate MongoDB instance and must not count in the dashboard unless the user asks.
Implemented with a **sharded cluster + zone sharding** (not a second, unrelated database): the app still sees
one logical `todoapp.tasks` collection through one router, MongoDB decides the physical placement.

### 12.1 Topology (`docker-compose.yml`, all `mongo:8.0`, no auth, dev only)

| Container | Role |
|-----------|------|
| `todoapp-cfg` | config server, replica set `cfgRS` (cluster metadata: shards, zones, chunks) |
| `todoapp-shard-public` | shard `rsPublic`, zone `PUBLIC` |
| `todoapp-shard-private` | shard `rsPrivate`, zone `PRIVATE` |
| `todoapp-mongos` | router — the only published port, `127.0.0.1:27018` |
| `todoapp-mongo-init` | one-shot cluster setup, TypeScript: `docker/mongo-init/src/init-cluster.ts` (idempotent) |

Each shard is a **single-member replica set** (shards must be replica sets). That gives data placement but no
failover; adding members to a shard would add high availability without any app change.
Replica sets are initiated by the containers' healthchecks; `mongos` starts once all three are primary.

### 12.2 Shard key and zones

- Shard key **`{ visibility: 1, _id: 1 }`** — `visibility` (`"Public"`/`"Private"`) selects the zone, `_id` gives
  cardinality so chunks can still be split.
- Zone ranges cover the whole key space:

  | Range | Zone |
  |-------|------|
  | `{MinKey, MinKey}` .. `{"Private", MinKey}` | PUBLIC (normally empty: missing/invalid visibility) |
  | `{"Private", MinKey}` .. `{"Public", MinKey}` | PRIVATE |
  | `{"Public", MinKey}` .. `{MaxKey, MaxKey}` | PUBLIC |

  PUBLIC needs two ranges because it sits on both sides of PRIVATE (`"Private"` sorts before `"Public"`). The first one
  stays empty as long as only the app writes (it only writes `"Public"`/`"Private"`). Without it that part of the key
  space has no zone and MongoDB placed it on the private shard; with it, *only* `"Private"` can ever go there.

  PRIVATE ends at `{"Public", MinKey}`, not `{"Private", MaxKey}`: chunk upper bounds are exclusive, while a query on
  `visibility: "Private"` has the inclusive bound `{"Private", MaxKey}` — that point would belong to a public chunk
  and mongos would broadcast the query to both shards.
- Zones are defined before `shardCollection`, so the empty collection is pre-split onto the right shards.

### 12.3 How the app uses it

| Operation | Filter | Routing |
|-----------|--------|---------|
| list, "Include private" off (default) | `visibility: "Public"` | public shard only |
| list, "Include private" on | none | both shards (scatter-gather, merged by mongos) |
| dashboard, toggle off (default) | pipelines start with `$match { visibility: "Public" }` | public shard only — private data is never read |
| dashboard, toggle on | no visibility match | both shards |
| status toggle / delete from list | `{ visibility, _id }` | one shard |
| open task by id | `{ _id }` | both shards (id alone isn't the key prefix) |
| save task | `{ visibility: <current>, _id, version }` | one shard |
| save with the "Private" switch changed | same filter, replacement has the new `visibility` | **shard key update**: mongos moves the document to the other shard (retryable write, internal distributed transaction) |

- All secondary indexes start with `visibility`. The text index deliberately does not: a compound text index requires
  equality on its prefix in every `$text` query, which would break searching across both shards.
- `StatsService.GetReportAsync(includePrivate)` passes the scope explicitly (no shared state between concurrent reports).

### 12.4 UI

- Task list: switch **"🔒 Include private"** (`?private=true`, kept by "Clear all"). Private rows: violet left border,
  tinted background, `🔒 PRIVATE` tag.
- Task form: **"🔒 Private task"** switch; when it differs from the stored value the form says the task will be moved.
- Statistics: switch **"🔒 Include private tasks"** + a line saying which shard(s) the queries hit.

### 12.5 Verifying / demo

```
docker compose up -d
docker exec todoapp-mongos mongosh --quiet /scripts/cluster-check.js
```

Prints zones, document counts read **directly from each shard** (bypassing mongos), `explain()` routing
(`SINGLE_SHARD` vs `SHARD_MERGE`) for list and dashboard queries, and the chunk → shard map.
(In Git Bash prefix with `MSYS_NO_PATHCONV=1`.)

---

## 13. Running on any machine (Docker only)

Requirements: Docker with Compose v2. Nothing else (no .NET SDK, no MongoDB).

```
git clone <repo> && cd ToDoAppMongoDb
docker compose up -d --build        # first run builds the app image and bootstraps the cluster
# → http://localhost:8080
docker compose down                 # stop, keep data
docker compose down -v              # stop and wipe all data (re-seeded on next start)
```

- `Dockerfile` (solution root): multi-stage — `dotnet/sdk:11.0` publishes the web project, `dotnet/aspnet:11.0` runs it
  as the non-root `app` user on port 8080. Restore runs again after the full source is copied, otherwise the Blazor
  framework scripts (`_framework/blazor.web.js`) are missing from the publish output.
- The `app` service starts only after `mongo-init` has finished (`service_completed_successfully`), so the sharded
  collection and zones exist before the app seeds demo data.
- Configuration comes from environment variables in `docker-compose.yml` (`Mongo__ConnectionString=mongodb://mongos:27017/`,
  `Mongo__SeedDemoData=true`); `appsettings.Development.json` is not part of the image.
- For development from the IDE, `docker compose up -d mongo-init` (starts the cluster and bootstraps it) is enough; the app run from Rider
  connects to `localhost:27018`.

---

## 14. Database setup at a glance

Two pieces, run in this order. Each is safe to run again (it skips what already exists).

| # | What | Where | Runs when | Needs |
|---|------|-------|-----------|-------|
| 1 | **Cluster**: register shards, label them with zones (PUBLIC / PRIVATE), create database `todoapp`, map shard-key ranges to zones, create `todoapp.tasks` as a sharded collection (key `{ visibility: 1, _id: 1 }`) | `docker/mongo-init/src/init-cluster.ts` (steps) + `src/cluster.ts` (typed admin commands) | `docker compose up` (container `mongo-init`, before the app starts) | admin access to `mongos` |
| 2 | **Indexes** the app's queries need (6 indexes + the text index) | `ToDoAppMongoDb/Data/TaskIndexes.cs` | app startup, via `Data/DatabaseSetup.cs` | normal read/write |
| 3 | **Demo data**: 26 public + 6 private tasks, only into an empty collection, only if seeding is on (`Mongo__SeedDemoData=true` in Docker, always in Development) | `ToDoAppMongoDb/Data/SeedData.cs` | app startup, via `Data/DatabaseSetup.cs` | normal read/write |

The cluster setup is a small TypeScript project (`docker/mongo-init/`: `package.json`, strict `tsconfig.json`, own
`Dockerfile`). It uses the official Node.js MongoDB driver; every sharding command (`addShard`, `addShardToZone`,
`enableSharding`, `updateZoneKeyRange`, `shardCollection`) is a typed method on `ClusterAdmin`, and zone names /
visibility values are literal union types (`"PUBLIC" | "PRIVATE"`, `"Public" | "Private"`), so a typo such as
`"private"` fails `tsc` during `docker compose build` instead of silently sending private tasks to the public shard.
If the setup fails, the container exits non-zero and compose does not start the app.
To type-check locally: `cd docker/mongo-init && npm ci && npm run typecheck`.

Why split between the script and the app:
- Sharding/zones are an **operations** decision (which machine holds what) and need admin rights — done once by the cluster setup.
- Indexes and demo data are what the **code** depends on — versioned with the code, and they also work on a plain single
  MongoDB (that's how the integration tests run: they call `TaskIndexes.EnsureAsync` on a throwaway collection).

The collection itself is never created explicitly by the app: `shardCollection` (step 1) creates it. On a plain
MongoDB (tests) the first insert creates it.

How to look at the result: `docker exec todoapp-mongos mongosh --quiet /scripts/cluster-check.js` (zones, documents per
shard, query routing) and `db.tasks.getIndexes()` in `mongosh`.

---

## 15. Live updates: change streams

Open pages update by themselves when tasks change elsewhere (another browser, another user, `mongosh`).

```
MongoDB (mongos) ──change stream──► TaskChangeFeed (one per app, BackgroundService)
                                          │ TaskChanged(Kind, Id, Visibility)   — no task contents
                          ┌───────────────┼────────────────┐
                          ▼               ▼                ▼
                     Tasks list        Statistics       Task edit
                  reload + flash row   recompute     "changed by someone else"
```

- **`Services/TaskChangeFeed.cs`**: `tasks.WatchAsync(...)` filtered to insert/update/replace/delete. Opened through
  mongos, one stream covers both shards (MongoDB merges them in cluster-time order). Requires a replica set or
  sharded cluster — the dev cluster is one; the tests use a single-node replica set (`WithReplicaSet()`).
- **Visibility without reading the task**: on a sharded collection every event's `documentKey` contains the full shard
  key `{ visibility, _id }`. Pages showing public tasks only ignore `Private` events; unknown visibility (unsharded
  collection) counts as relevant.
- **Moving a task between shards** arrives as `delete` (old shard, old visibility) + `insert` (new shard). A public-only
  list therefore sees the delete half when a task becomes private and drops it from view.
- **Resume token**: kept after every batch. After a connection error the feed retries every 5 s and continues from the
  token, so changes made during the outage are still delivered (verified by restarting `mongos`). If the token is no
  longer valid it starts fresh.
- **Debounce** (`DebouncedAction`): bursts (e.g. 32 demo inserts) cause one reload, 300 ms after the last event.
- **Latency on a sharded cluster**: mongos only returns an event once *every* shard has reported a cluster time past it
  (that keeps the merged stream in order). An idle shard reports only through a periodic no-op oplog write, by default
  every 10 s (`periodicNoopIntervalSecs`) — measured: events arrived 2–9 s after the write. Both shards therefore start
  with `--setParameter periodicNoopIntervalSecs=1` (the minimum) → events arrive ~1 s after the write.
- Events arrive on a background thread → components apply them via `InvokeAsync`. Pages unsubscribe in `Dispose`.
- Own edits also come back as events; the list just reloads, the edit page ignores the echo of its own save.
- Header badge **● Live / Offline** (`Components/Shared/LiveIndicator`) shows whether the stream is open.

Demo: open the app in two windows, tick a task in one → the other updates and flashes the row. Switch a task to
private → it disappears from the other window's public list.
