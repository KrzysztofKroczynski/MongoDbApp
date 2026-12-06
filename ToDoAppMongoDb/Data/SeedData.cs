using ToDoAppMongoDb.Domain;

namespace ToDoAppMongoDb.Data;

/// <summary>Demo dataset covering every task type and every stats section.</summary>
public static class SeedData
{
    /// <summary>Private demo tasks — stored on the private shard, excluded from stats unless toggled on.</summary>
    public static List<TaskItem> CreatePrivate(DateTime nowUtc)
    {
        var today = nowUtc.Date;
        DateTime D(int days) => DateTime.SpecifyKind(today.AddDays(days), DateTimeKind.Utc);

        var list = new List<TaskItem>
        {
            new SimpleTask { Title = "Buy a mechanical keyboard the neighbours will hate", Categories = ["personal"], Custom = new() { ["switches"] = "clicky blue, obviously" } },
            new DeadlineTask { Title = "Eye check-up after 3 years of dark mode at 3 a.m.", Categories = ["health"], DueDate = D(2), Priority = 4 },
            new DeadlineTask { Title = "Clear browser history before the laptop goes in for repair", Categories = ["personal"], DueDate = D(-2), Priority = 3 }, // overdue
            new ProjectTask
            {
                Title = "Apply to goat farms that don't use Jira", Project = "Escape plan: goat farming", Categories = ["career"], Priority = 5,
                Status = TodoStatus.InProgress, DueDate = D(6), EstimatedHours = 6, Custom = new() { ["farm"] = "Agile Goats Ltd." }
            },
            new ProjectTask
            {
                Title = "Remove \"Excel wizard\" from my CV", Project = "Escape plan: goat farming", Categories = ["career"], Priority = 4,
                Status = TodoStatus.Done, CompletedAt = nowUtc.AddDays(-3), EstimatedHours = 2
            },
            new ChecklistTask
            {
                Title = "Hide side project from my manager", Categories = ["personal"],
                Items = [new() { Text = "rename repo to definitely-not-a-startup", Done = true }, new() { Text = "close the 47 Stack Overflow tabs" }, new() { Text = "stop smiling during standup" }]
            }
        };

        for (var i = 0; i < list.Count; i++)
        {
            list[i].Visibility = TaskVisibility.Private;
            list[i].CreatedAt = list[i].CompletedAt?.AddDays(-2) ?? nowUtc.AddDays(-10 + i);
            list[i].UpdatedAt = list[i].CompletedAt ?? list[i].CreatedAt;
            list[i].Version = 1;
        }

        return list;
    }

    public static List<TaskItem> Create(DateTime nowUtc)
    {
        var today = nowUtc.Date;
        DateTime D(int days) => DateTime.SpecifyKind(today.AddDays(days), DateTimeKind.Utc);

        var list = new List<TaskItem>
        {
            // --- simple ---
            Simple("Call mom and explain what I do for a living (again)", ["home"], TodoStatus.Todo),
            Simple("Water the plants (they don't auto-scale)", ["home"], TodoStatus.Done, completedDaysAgo: 2),
            Simple("Read the MongoDB aggregation docs past page 1", ["university", "learning"], TodoStatus.InProgress),
            Simple("Book dentist: teeth hurt from grinding over merge conflicts", ["health"], TodoStatus.Todo,
                custom: new() { ["phone"] = "+48 123 456 789" }),

            // --- deadline ---
            Deadline("Pay electricity bill (the GPU says thanks)", ["home", "finance"], D(5), 4, TodoStatus.Todo),
            Deadline("Submit tax return (git revert does not work here)", ["finance"], D(-3), 5, TodoStatus.Todo),               // overdue
            Deadline("Renew car insurance: no rollback for crashes", ["finance", "car"], D(14), 3, TodoStatus.Todo),
            Deadline("Wish grandma happy birthday (set a cron job this time)", ["home"], D(-10), 2, TodoStatus.Done, completedDaysAgo: 11),
            Deadline("Return library books (not the npm kind)", ["university"], D(1), 2, TodoStatus.Todo),
            Deadline("Hand in databases assignment; DROP TABLE excuses;", ["university"], D(-1), 5, TodoStatus.InProgress), // overdue

            // --- project ---
            Project("Design data model (schemaless is not planless)", "Yet Another To-Do App", ["university", "work"], 4, TodoStatus.Done, D(-14), 3, completedDaysAgo: 15),
            Project("Implement repository", "Yet Another To-Do App", ["university", "work"], 4, TodoStatus.Done, D(-7), 5, completedDaysAgo: 8,
                custom: new() { ["branch"] = "feature/final-final-v2" }),
            Project("Make stats page look like we know what we're doing", "Yet Another To-Do App", ["university"], 3, TodoStatus.InProgress, D(3), 6,
                custom: new() { ["reviewer"] = "the intern who knows CSS", ["branch"] = "feature/stats-please-work" }),
            Project("Write tests (right after it works in prod)", "Yet Another To-Do App", ["university"], 2, TodoStatus.Todo, D(10), 4),
            Project("Prepare demo, sacrifice a keyboard to the demo gods", "Yet Another To-Do App", ["university"], 3, TodoStatus.Todo, D(12), 2),

            Project("Buy a server rack \"for the homelab\", not for fun", "Homelab", ["home"], 2, TodoStatus.Done, null, 2, completedDaysAgo: 20),
            Project("Run Ethernet through the kitchen walls", "Homelab", ["home"], 3, TodoStatus.InProgress, D(7), 8),
            Project("Fix the bathroom tap (memory leak in hardware)", "Homelab", ["home"], 4, TodoStatus.Todo, D(-2), 1.5), // overdue

            Project("Explain why \"one small change\" took 3 sprints", "Legacy monolith", ["work"], 5, TodoStatus.Done, D(-21), 10, completedDaysAgo: 22),
            Project("Translate client meeting into actual requirements", "Legacy monolith", ["work"], 2, TodoStatus.Done, null, 1, completedDaysAgo: 4),
            Project("Migrate CI off the bash script nobody understands", "Legacy monolith", ["work", "devops"], 4, TodoStatus.InProgress, D(9), 12,
                custom: new() { ["ticket"] = "OPS-142" }),
            Project("Update dependencies, summon 1,342 breaking changes", "Legacy monolith", ["work", "devops"], 1, TodoStatus.Todo, null, null),

            // --- checklist ---
            Checklist("Groceries for crunch week", ["shopping", "home"], TodoStatus.Todo, null,
                ("coffee", true), ("more coffee", false), ("energy drinks", true), ("a vegetable, allegedly", false)),
            Checklist("Packing for the tech conference", ["travel"], TodoStatus.InProgress, null,
                ("laptop stickers", true), ("3 chargers, 0 adapters", true), ("clothes that aren't free hoodies", false)),
            Checklist("Christmas gifts", ["shopping"], TodoStatus.Todo, null,
                ("mom: a new printer, so she stops calling me", false), ("dad: password manager he will never use", false), ("sister: Raspberry Pi for the drawer", true)),
            Checklist("Weekend chores", ["home"], TodoStatus.Done, 6,
                ("vacuum crumbs out of the keyboard", true), ("laundry: all 7 identical hoodies", true))
        };

        // Spread createdAt in the past so sorting by "created" is meaningful.
        for (var i = 0; i < list.Count; i++)
        {
            var created = nowUtc.AddDays(-30 + i).AddHours(-i);
            if (list[i].CompletedAt is { } c && created > c) created = c.AddDays(-1);
            list[i].CreatedAt = created;
            list[i].UpdatedAt = list[i].CompletedAt ?? created;
            list[i].Version = 1;
        }

        return list;

        DateTime? Completed(int? daysAgo) => daysAgo is { } d ? nowUtc.AddDays(-d) : null;

        SimpleTask Simple(string title, List<string> cats, TodoStatus status, int? completedDaysAgo = null,
            Dictionary<string, string>? custom = null) =>
            new() { Title = title, Categories = cats, Status = status, CompletedAt = Completed(completedDaysAgo), Custom = custom };

        DeadlineTask Deadline(string title, List<string> cats, DateTime due, int priority, TodoStatus status,
            int? completedDaysAgo = null) =>
            new()
            {
                Title = title, Categories = cats, DueDate = due, Priority = priority, Status = status,
                CompletedAt = Completed(completedDaysAgo)
            };

        ProjectTask Project(string title, string project, List<string> cats, int priority, TodoStatus status,
            DateTime? due, double? hours, int? completedDaysAgo = null, Dictionary<string, string>? custom = null) =>
            new()
            {
                Title = title, Project = project, Categories = cats, Priority = priority, Status = status,
                DueDate = due, EstimatedHours = hours, CompletedAt = Completed(completedDaysAgo), Custom = custom
            };

        ChecklistTask Checklist(string title, List<string> cats, TodoStatus status, int? completedDaysAgo,
            params (string Text, bool Done)[] items) =>
            new()
            {
                Title = title, Categories = cats, Status = status, CompletedAt = Completed(completedDaysAgo),
                Items = items.Select(i => new ChecklistItem { Text = i.Text, Done = i.Done }).ToList()
            };
    }
}
