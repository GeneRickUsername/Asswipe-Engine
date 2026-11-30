using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Reflection;
using Asswipe.Editor.Models;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Asswipe.Editor.ViewModels;

public partial class MainViewModel
{
    private readonly Dictionary<string, EditorRegistration> _registrations = new();
    private readonly Dictionary<string, object> _viewModelCache = new();

    [ObservableProperty]
    private object? _activeEditorViewModel;

    public ObservableCollection<EditorRegistration> AvailableEditors { get; } = new();

    [RelayCommand]
    private void OpenEditorMenu()
    {
        IsServerBrowserOpen = false;
        ActiveEditorId = null;
        IsEditorMenuOpen = true;
    }

    [RelayCommand]
    private void CloseEditorMenu()
    {
        IsEditorMenuOpen = false;
        ActiveEditorId = null;
    }

    public void DiscoverEditors(params Assembly[] extraAssemblies)
    {
        var assemblies = AppDomain.CurrentDomain.GetAssemblies()
            .Concat(extraAssemblies ?? Array.Empty<Assembly>())
            .Where(a => !a.IsDynamic)
            .Distinct();

        var editorTypes = assemblies
            .SelectMany(SafeGetTypes)
            .Where(t =>
                t.IsClass &&
                !t.IsAbstract &&
                typeof(IEditorToolViewModel).IsAssignableFrom(t) &&
                t.GetConstructor(Type.EmptyTypes) != null);

        foreach (var type in editorTypes)
        {
            if (Activator.CreateInstance(type) is not IEditorToolViewModel vm)
                continue;

            if (string.IsNullOrWhiteSpace(vm.EditorId) || _registrations.ContainsKey(vm.EditorId))
                continue;

            var registration = new EditorRegistration(
                vm.EditorId,
                vm.EditorTitle,
                vm.EditorDescription,
                () => vm);

            _registrations[vm.EditorId] = registration;
            _viewModelCache[vm.EditorId] = vm;
            AvailableEditors.Add(registration);
        }
    }

    private static IEnumerable<Type> SafeGetTypes(Assembly assembly)
    {
        try
        {
            return assembly.GetTypes();
        }
        catch (ReflectionTypeLoadException ex)
        {
            return ex.Types.Where(t => t != null)!;
        }
    }

    public void RegisterEditor(EditorRegistration registration)
    {
        if (_registrations.ContainsKey(registration.Id))
            return;

        _registrations[registration.Id] = registration;
        AvailableEditors.Add(registration);
    }

    public void RegisterEditors(IEnumerable<EditorRegistration> registrations)
    {
        foreach (var reg in registrations)
            RegisterEditor(reg);
    }

    [RelayCommand]
    private void LaunchEditor(string? editorId)
    {
        if (string.IsNullOrWhiteSpace(editorId))
            return;

        if (!_registrations.TryGetValue(editorId, out var reg))
            return;

        if (!_viewModelCache.TryGetValue(editorId, out var vm))
        {
            vm = reg.CreateViewModel();
            _viewModelCache[editorId] = vm;
        }

        IsServerBrowserOpen = false;
        IsEditorMenuOpen = true;
        ActiveEditorId = editorId;
        ActiveEditorViewModel = vm;
    }

    [RelayCommand]
    private void BackToEditorList()
    {
        ActiveEditorId = null;
        ActiveEditorViewModel = null;
    }
}