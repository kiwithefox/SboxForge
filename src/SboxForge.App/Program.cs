using SboxForge.App;

string[] lowered = args.Select(a => a.ToLowerInvariant()).ToArray();
{
    // Flags are recognised in any position (e.g. --out dir --import map.bsp).
    if (lowered.Any(a => a is "--smoke" or "-smoke" or "smoke")) return HeadlessJobs.RunSmoke();
    if (lowered.Any(a => a is "--import" or "-import" or "import")) return HeadlessJobs.Run(args);
    if (lowered.Any(a => a is "--help" or "-h" or "/?" or "help"))
    {
        Console.WriteLine("SboxForge - s&box / Source 1 .bsp map editor and addon exporter");
        Console.WriteLine();
        Console.WriteLine("Usage:");
        Console.WriteLine("  SboxForge.App [--open <map.bsp>] [--theme <name>]");
        Console.WriteLine("                                      Launch the editor UI (optionally importing a BSP)");
        Console.WriteLine("      --theme <name>                  Colour theme: Forge Dark, Kiwi Green, Midnight Purple, Ocean Blue,");
        Console.WriteLine("                                      Ember Red, Daylight, High Contrast (default: last used theme)");
        Console.WriteLine("  SboxForge.App --smoke               Run the headless pipeline self-check");
        Console.WriteLine("  SboxForge.App --import <map.bsp> --out <addonDir> [options]");
        Console.WriteLine("      --ident <addon_ident>           Addon ident to write into the export");
        Console.WriteLine("      --scale <n>                     World scale (default 1.0)");
        Console.WriteLine("      --merged                        Merge render meshes per material instead of convex solids");
        Console.WriteLine("      --vpk <gameDir>                 Game / mod folder to discover VPK archives from");
        Console.WriteLine("      --clips / --no-props / --no-displacements / --no-brush-entities / --no-lights");
        Console.WriteLine("      --no-steam                      Skip installed Steam content (with --import)");
        return 0;
    }
}
return EditorApplication.Run(args);
