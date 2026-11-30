using System;
using System.Collections.ObjectModel;
using System.Net;
using System.Threading.Tasks;
using Arch.Core;
using Asswipe.Client.Services;
using Asswipe.Editor.Models;
using Asswipe.Shared.Engine;
using Asswipe.Shared.Engine.Visualizer;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LiteNetLib;
using LiteNetLib.Utils;

namespace Asswipe.Editor.ViewModels;

public sealed record EditorToolOption(string Id, string Title, string Description);

