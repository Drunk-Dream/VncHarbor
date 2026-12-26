using VncHarbor.Core;

namespace VncHarbor.App;

// Reserved .example names, original synthetic artwork, no captured desktops.
internal static class PreviewFixtures
{
    public static ConnectionTile[] Create()
    {
        var groups = new Dictionary<string, Guid>();
        var now = DateTimeOffset.UtcNow;
        ConnectionTile Tile(string name, string host, string group, int art, bool open, bool favorite, int minutes)
        {
            groups.TryAdd(group, Guid.NewGuid());
            var profile = new ConnectionProfile(Guid.NewGuid(), name, host, GroupId: groups[group],
                IsFavorite: favorite, LastConnected: now.AddMinutes(-minutes));
            return new(profile, group, art, open);
        }

        return
        [
            Tile("Atlas workstation", "atlas.studio.example", "Studio", 0, true, true, 2),
            Tile("Tidepool", "tidepool.lab.example", "Research", 1, false, true, 18),
            Tile("Copper Canyon", "canyon.render.example", "Studio", 2, true, false, 47),
            Tile("North observatory", "north.lab.example", "Research", 3, false, false, 61),
            Tile("Build runner 04", "runner04.infra.example", "Infrastructure", -1, false, false, 112),
            Tile("Canopy", "canopy.design.example", "Studio", 4, false, true, 135),
            Tile("Sierra staging", "sierra.stage.example", "Sandbox", 5, false, false, 201),
            Tile("Iris render node", "iris.render.example", "Studio", 0, false, false, 293),
            Tile("Prototype workstation — display validation", "prototype.display.example", "Research", 1, true, false, 361),
            Tile("Vector console", "vector.infra.example", "Infrastructure", -1, false, false, 1460),
            Tile("Fjord preview", "fjord.preview.example", "Sandbox", 3, false, true, 2900),
            Tile("Juniper archive", "juniper.archive.example", "Research", 4, false, false, 4410)
        ];
    }
}
