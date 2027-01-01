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
        Console.WriteLine("  SboxForge.App [--open <map.bsp | project.sforge>] [--theme <name>]");
        Console.WriteLine("                                      Launch the editor UI (optionally opening a BSP or project)");
        Console.WriteLine("      --theme <name>                  Colour theme: Forge Dark, Kiwi Green, Midnight Purple, Ocean Blue,");
        Console.WriteLine("                                      Ember Red, Daylight, High Contrast (default: last used theme)");
        Console.WriteLine("  SboxForge.App --smoke               Run the headless pipeline self-check");
        Console.WriteLine("  SboxForge.App --import <path...> [--out <addonDir>] [options]");
        Console.WriteLine("                                      Import one or more .bsp files, folders or @list.txt files");
        Console.WriteLine("      --out <addonDir>                Output folder (single map: addon root; batch: one folder per map)");
        Console.WriteLine("      --ident <addon_ident>           Addon ident to write into the export (batch: name prefix)");
        Console.WriteLine("      --scale <n>                     World scale (default 1.0)");
        Console.WriteLine("      --merged                        Merge render meshes per material instead of convex solids");
        Console.WriteLine("      --vpk <gameDir>                 Game / mod folder to discover VPK archives from (repeatable)");
        Console.WriteLine("      --clips / --no-props / --no-displacements / --no-brush-entities / --no-lights");
        Console.WriteLine("      --no-steam                      Skip installed Steam content (with --import)");
        Console.WriteLine("      --no-polish                     Turn off auto polish (smooth mesh normals and new normal-map textures)");
        Console.WriteLine("      --summary <file>                Write a JSON batch summary (default: <out>\\sboxforge_batch_summary.json)");
        Console.WriteLine("      --recursive                     Search folders for .bsp files recursively");
        return 0;
    }
}
return EditorApplication.Run(args);
