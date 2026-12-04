using Unchudification.Models;

namespace Unchudification.Services;

public interface IGameProfileStore
{
    IReadOnlyList<GameProfile> Load();
    void Save(IEnumerable<GameProfile> profiles);
}
