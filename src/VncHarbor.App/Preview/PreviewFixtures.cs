namespace VncHarbor.App;

// Reserved .example names, original synthetic artwork, no captured desktops.
internal static class PreviewFixtures
{
    public static ConnectionTile[] Create() =>
    [
        new("Atlas workstation", "atlas.studio.example", "Studio", 0, true, true, 2),
        new("Tidepool", "tidepool.lab.example", "Research", 1, false, true, 18),
        new("Copper Canyon", "canyon.render.example", "Studio", 2, true, false, 47),
        new("North observatory", "north.lab.example", "Research", 3, false, false, 61),
        new("Build runner 04", "runner04.infra.example", "Infrastructure", -1, false, false, 112),
        new("Canopy", "canopy.design.example", "Studio", 4, false, true, 135),
        new("Sierra staging", "sierra.stage.example", "Sandbox", 5, false, false, 201),
        new("Iris render node", "iris.render.example", "Studio", 0, false, false, 293),
        new("Prototype workstation — display validation", "prototype.display.example", "Research", 1, true, false, 361),
        new("Vector console", "vector.infra.example", "Infrastructure", -1, false, false, 1460),
        new("Fjord preview", "fjord.preview.example", "Sandbox", 3, false, true, 2900),
        new("Juniper archive", "juniper.archive.example", "Research", 4, false, false, 4410)
    ];
}
