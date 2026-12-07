using System.Text;
using Asswipe.Shared.Components.UI;

namespace Asswipe.Client.Systems.UI.DevTools;

public sealed record ConsoleCommand(string Name, string Usage, string Help, Action<ConsoleContext> Execute, string[] Aliases);

