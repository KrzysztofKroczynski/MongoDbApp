using MongoDB.Bson;
using MongoDB.Driver;
using ToDoAppMongoDb.Data;
using ToDoAppMongoDb.Domain;
using ToDoAppMongoDb.Services;

namespace ToDoAppMongoDb.Tests;

[Collection(MongoCollection.Name)]
public sealed class TaskRepositoryTests(MongoFixture fx)
{
    private static readonly DateTime Today = DateTime.UtcNow.Date;

    private async Task<(TaskRepository Repo, IMongoCollection<TaskItem> Col)> CreateAsync()
    {
        var col = await fx.NewCollectionAsync();
        return (new TaskRepository(col), col);
    }

    [Fact]
    public async Task Each_type_round_trips_with_its_own_fields_and_discriminator()
    {
        var (repo, col) = await CreateAsync();

        var ids = new[]
        {
            await repo.CreateAsync(new SimpleTask { Title = "s", Categories = [" Home ", "home"] }),
            await repo.CreateAsync(new DeadlineTask { Title = "d", DueDate = Today.AddDays(2), Priority = 9 }),
            await repo.CreateAsync(new ProjectTask { Title = "p", Project = " Alpha ", Priority = 2, EstimatedHours = 1.5,
                Custom = new() { ["reviewer"] = "Ann" } }),
            await repo.CreateAsync(new ChecklistTask { Title = "c", Items = [new() { Text = "a" }, new() { Text = " " }] })
        };

        var s = Assert.IsType<SimpleTask>(await repo.GetAsync(ids[0]));
        Assert.Equal(["home"], s.Categories); // normalized + deduplicated

        var d = Assert.IsType<DeadlineTask>(await repo.GetAsync(ids[1]));
        Assert.Equal(5, d.Priority); // clamped
        Assert.Equal(Today.AddDays(2), d.DueDate);

        var p = Assert.IsType<ProjectTask>(await repo.GetAsync(ids[2]));
        Assert.Equal("Alpha", p.Project);
        Assert.Equal("Ann", p.Custom!["reviewer"]);

        var c = Assert.IsType<ChecklistTask>(await repo.GetAsync(ids[3]));
        Assert.Single(c.Items); // blank item dropped

        // Raw BSON: discriminator is "type", absent fields are not stored at all.
        var raw = col.Database.GetCollection<BsonDocument>(col.CollectionNamespace.CollectionName);
        var simpleDoc = await raw.Find(new BsonDocument("_id", ObjectId.Parse(ids[0]))).SingleAsync();
        Assert.Equal("simple", simpleDoc["type"].AsString);
        Assert.False(simpleDoc.Contains("priority"));
        Assert.False(simpleDoc.Contains("description"));
        Assert.False(simpleDoc.Contains("_t"));
        Assert.Equal("Todo", simpleDoc["status"].AsString);
    }

    [Fact]
    public async Task Filters_by_category_priority_date_text_type_project_and_custom_field()
    {
        var (repo, _) = await CreateAsync();
        await repo.CreateAsync(new SimpleTask { Title = "Buy milk", Categories = ["home", "shopping"] });
        await repo.CreateAsync(new DeadlineTask { Title = "Pay rent", Categories = ["home", "finance"], DueDate = Today.AddDays(-1), Priority = 5 });
        await repo.CreateAsync(new DeadlineTask { Title = "File taxes", Categories = ["finance"], DueDate = Today.AddDays(10), Priority = 2 });
        await repo.CreateAsync(new ProjectTask { Title = "Write report", Project = "Work", Categories = ["work"], Priority = 4,
            Custom = new() { ["ticket"] = "OPS-1" } });
        await repo.CreateAsync(new DeadlineTask { Title = "Old done", Categories = ["home"], DueDate = Today.AddDays(-5), Priority = 1,
            Status = TodoStatus.Done });

        async Task<string[]> Titles(TaskQuery q) =>
            (await repo.SearchAsync(q with { Sort = TaskSort.TitleAsc })).Items.Select(t => t.Title).ToArray();

        Assert.Equal(["Buy milk", "File taxes", "Old done", "Pay rent"], await Titles(new() { Categories = ["home", "finance"] }));
        Assert.Equal(["Pay rent"], await Titles(new() { Categories = ["home", "finance"], MatchAllCategories = true }));
        Assert.Equal(["Pay rent", "Write report"], await Titles(new() { MinPriority = 4 }));
        Assert.Equal(["File taxes"], await Titles(new() { DueFrom = Today, DueTo = Today.AddDays(10) }));
        Assert.Equal(["Pay rent"], await Titles(new() { OverdueOnly = true }));
        Assert.Equal(["Pay rent"], await Titles(new() { Text = "rent" }));
        Assert.Equal(["Buy milk"], await Titles(new() { Type = TaskType.Simple }));
        Assert.Equal(["Write report"], await Titles(new() { Project = "Work" }));
        Assert.Equal(["Write report"], await Titles(new() { CustomKey = "ticket" }));
        Assert.Equal(["Write report"], await Titles(new() { CustomKey = "ticket", CustomValue = "ops-1" }));
        Assert.Empty(await Titles(new() { CustomKey = "ticket", CustomValue = "OPS" }));
        Assert.Equal(5, (await Titles(new() { CustomKey = "$where" })).Length); // invalid key ignored, not injected

        var page = await repo.SearchAsync(new TaskQuery { PageSize = 2, Page = 2, Sort = TaskSort.TitleAsc });
        Assert.Equal(5, page.Total);
        Assert.Equal(3, page.TotalPages);
        Assert.Equal(["Old done", "Pay rent"], page.Items.Select(t => t.Title));
    }

    [Fact]
    public async Task Full_text_search_covers_categories_and_custom_field_names_and_values()
    {
        var (repo, col) = await CreateAsync();
        await repo.CreateAsync(new SimpleTask { Title = "Alpha", Categories = ["gardening"] });
        await repo.CreateAsync(new SimpleTask { Title = "Beta", Custom = new() { ["reviewer"] = "Kowalski" } });
        await repo.CreateAsync(new SimpleTask { Title = "Gamma", Description = "nothing special" });

        async Task<string[]> Search(string text) =>
            (await repo.SearchAsync(new TaskQuery { Text = text, Sort = TaskSort.TitleAsc })).Items.Select(t => t.Title).ToArray();

        Assert.Equal(["Alpha"], await Search("gardening"));       // category
        Assert.Equal(["Beta"], await Search("reviewer"));         // custom field name
        Assert.Equal(["Beta"], await Search("kowalski"));         // custom field value, case-insensitive
        Assert.Equal(["Gamma"], await Search("special"));         // description still works
        Assert.Equal(["Alpha", "Beta"], await Search("gardening kowalski")); // OR semantics of $text

        // Stored with the attribute pattern.
        var raw = col.Database.GetCollection<BsonDocument>(col.CollectionNamespace.CollectionName);
        var beta = await raw.Find(new BsonDocument("title", "Beta")).SingleAsync();
        Assert.Equal(new BsonArray { new BsonDocument { ["k"] = "reviewer", ["v"] = "Kowalski" } }, beta["custom"]);
    }

    [Fact]
    public async Task Update_with_stale_version_throws_and_type_change_replaces_document_shape()
    {
        var (repo, _) = await CreateAsync();
        var id = await repo.CreateAsync(new DeadlineTask { Title = "x", DueDate = Today, Priority = 3 });

        var first = (await repo.GetAsync(id))!;
        var second = (await repo.GetAsync(id))!;

        first.Title = "first";
        await repo.UpdateAsync(first);

        second.Title = "second";
        await Assert.ThrowsAsync<ConcurrencyException>(() => repo.UpdateAsync(second));

        var asChecklist = new ChecklistTask
        {
            Id = id, Version = first.Version, CreatedAt = first.CreatedAt, Title = "now a list",
            Items = [new() { Text = "one" }]
        };
        await repo.UpdateAsync(asChecklist);

        var stored = Assert.IsType<ChecklistTask>(await repo.GetAsync(id));
        Assert.Equal(3, stored.Version);
        Assert.Null(stored.DueDateValue);
    }

    [Fact]
    public async Task Status_change_maintains_completedAt_and_checklist_items_toggle_in_place()
    {
        var (repo, _) = await CreateAsync();
        var id = await repo.CreateAsync(new ChecklistTask { Title = "c", Items = [new() { Text = "a" }, new() { Text = "b" }] });

        await repo.SetStatusAsync(id, TodoStatus.Done);
        Assert.NotNull((await repo.GetAsync(id))!.CompletedAt);

        await repo.SetStatusAsync(id, TodoStatus.Todo);
        Assert.Null((await repo.GetAsync(id))!.CompletedAt);

        await repo.ToggleChecklistItemAsync(id, 1, true);
        var c = Assert.IsType<ChecklistTask>(await repo.GetAsync(id));
        Assert.False(c.Items[0].Done);
        Assert.True(c.Items[1].Done);
    }

    [Fact]
    public async Task Lookups_return_distinct_sorted_categories_and_projects()
    {
        var (repo, _) = await CreateAsync();
        await repo.CreateAsync(new SimpleTask { Title = "a", Categories = ["b", "a"] });
        await repo.CreateAsync(new ProjectTask { Title = "b", Project = "Zeta", Categories = ["a"] });
        await repo.CreateAsync(new ProjectTask { Title = "c", Project = "Alpha" });

        Assert.Equal(["a", "b"], await repo.GetCategoriesAsync());
        Assert.Equal(["Alpha", "Zeta"], await repo.GetProjectsAsync());
    }

    [Fact]
    public async Task Visibility_scopes_search_and_lookups()
    {
        var (repo, _) = await CreateAsync();
        await repo.CreateAsync(new SimpleTask { Title = "pub", Categories = ["shared", "public-only"] });
        await repo.CreateAsync(new ProjectTask { Title = "priv", Project = "Secret", Categories = ["shared", "private-only"],
            Visibility = TaskVisibility.Private });

        async Task<string[]> Titles(TaskVisibility? v) =>
            (await repo.SearchAsync(new TaskQuery { Visibility = v, Sort = TaskSort.TitleAsc })).Items.Select(t => t.Title).ToArray();

        Assert.Equal(["pub"], await Titles(TaskVisibility.Public));
        Assert.Equal(["priv"], await Titles(TaskVisibility.Private));
        Assert.Equal(["priv", "pub"], await Titles(null));

        Assert.Equal(["public-only", "shared"], await repo.GetCategoriesAsync(TaskVisibility.Public));
        Assert.Equal(["private-only", "public-only", "shared"], await repo.GetCategoriesAsync());
        Assert.Empty(await repo.GetProjectsAsync(TaskVisibility.Public));
        Assert.Equal(["Secret"], await repo.GetProjectsAsync(TaskVisibility.Private));
    }

    [Fact]
    public async Task Changing_visibility_updates_shard_key_and_old_visibility_is_required_in_filter()
    {
        var (repo, col) = await CreateAsync();
        var id = await repo.CreateAsync(new SimpleTask { Title = "move me" });

        var task = (await repo.GetAsync(id))!;
        task.Visibility = TaskVisibility.Private;
        await repo.UpdateAsync(task, originalVisibility: TaskVisibility.Public);

        var raw = col.Database.GetCollection<BsonDocument>(col.CollectionNamespace.CollectionName);
        var doc = await raw.Find(new BsonDocument("_id", ObjectId.Parse(id))).SingleAsync();
        Assert.Equal("Private", doc["visibility"].AsString);
        Assert.Equal(2, doc["version"].AsInt32);

        // Wrong "current" shard key → no match → reported as a conflict, nothing written.
        var stale = (await repo.GetAsync(id))!;
        stale.Title = "wrong shard";
        await Assert.ThrowsAsync<ConcurrencyException>(() => repo.UpdateAsync(stale, originalVisibility: TaskVisibility.Public));

        // Targeted ops with the wrong visibility don't touch the document either.
        Assert.False(await repo.DeleteAsync(id, TaskVisibility.Public));
        Assert.True(await repo.DeleteAsync(id, TaskVisibility.Private));
    }

    [Fact]
    public async Task Invalid_ids_are_handled_without_exceptions()
    {
        var (repo, _) = await CreateAsync();
        Assert.Null(await repo.GetAsync("not-an-id"));
        Assert.False(await repo.DeleteAsync("not-an-id"));
    }
}
