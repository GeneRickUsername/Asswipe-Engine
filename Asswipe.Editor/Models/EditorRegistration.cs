using System;

namespace Asswipe.Editor.Models;

public sealed class EditorRegistration
{
    public string Id { get; }
    public string Title { get; }
    public string Description { get; }
    public Func<object> CreateViewModel { get; }

    public EditorRegistration(
        string id,
        string title,
        string description,
        Func<object> createViewModel)
    {
        Id = id;
        Title = title;
        Description = description;
        CreateViewModel = createViewModel;
    }
}

