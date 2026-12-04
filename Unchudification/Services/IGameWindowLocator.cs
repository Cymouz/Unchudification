using Unchudification.Models;

namespace Unchudification.Services;

public interface IGameWindowLocator
{
    GameWindowLookupResult FindWindow(GameProfile profile);
}
