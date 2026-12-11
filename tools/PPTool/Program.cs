using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Xml.Linq;

namespace PPTool
{
    /// <summary>
    /// Herramienta de consola del proyecto PortablePerformance (no forma parte del mod).
    /// Automatiza: censo de repos (inventory), estado del juego (status), cierre del
    /// juego (stop), poda de repos de referencia (poda), copia a Mods (deploy) y
    /// prueba de carga (loadcheck).
    /// Sin paquetes externos; el unico proceso que lanza por fuera de si mismo es
    /// "git rev-parse HEAD" para el inventario y el propio juego en loadcheck.
    /// </summary>
    internal static class Program
    {
        // ---------- rutas fijas del entorno ----------
        private static readonly string ReposDir = @"D:\Juegos\Steam\stream\Performance";
        private static readonly string GameDir = @"D:\Juegos\Steam\steamapps\common\RimWorld";
        private static readonly string GameDataDir = @"D:\Juegos\Steam\stream\rimworld\gamedata";
        private static readonly string HarmonyWorkshopDir = @"D:\Juegos\Steam\steamapps\workshop\content\294100\2009463077";
        private static readonly string DeployDir = Path.Combine(GameDir, "Mods", "PortablePerformance");
        private static readonly string HarmonyDeployDir = Path.Combine(GameDir, "Mods", "Harmony");

        private static readonly string[] Repos =
        {
            "Performance-Fish",
            "PerformanceOptimizer",
            "RimWorld-ModularPerformanceTweaks",
            "YetAnotherOptimizer",
            "Axen-s-Performance-Enhancements",
            "MissileGirl",
            "SimplyMoreFPS",
            "FreePerformance",
        };

        // Segmentos de directorio excluidos del censo: rutas que contengan
        // \.git\ \obj\ \bin\ \Assemblies\ \deprecated\
        private static readonly string[] ExcludedSegments = { ".git", "obj", "bin", "Assemblies", "deprecated" };

        // Fuentes de terceros que viajan en el paquete deployado bajo
        // 1.7\Assemblies\Source\: derivados de Performance-Fish (MPL-2.0,
        // bradson), de Kingfisher (MPL-2.0/MIT) y de FreePerformance (MIT,
        // Brage Evjen); sustituyen al antiguo Ports.cs unico. SOURCES.md se
        // genera en el deploy con origen/licencia/commit por archivo.
        private sealed class DeploySourceInfo
        {
            public string Rel;      // ruta relativa bajo Source\PortablePerformance
            public string Origin;
            public string Url;
            public string License;
            public string Commit;
        }

        private static readonly string FishCommit = "a99972001e02d553a738611726cd9577ff41f86e";
        private static readonly string KingfisherCommit = "7271525e464b018723abe2bc62db95906abdb176";
        private static readonly string FreePerformanceCommit = "eac1a0611d16ba5f355875e1f3b5ee26ec40c9ac";
        private static readonly string PerformanceOptimizerCommit = "cbea30c94a9076e0ceb8e2b2bebdf9f663e8bd57";
        private static readonly string ModularCommit = "e1f5e1b4778bb0e6ba02a5eb1543de21c61b2ac2";

        private static readonly DeploySourceInfo[] DeploySources =
        {
            new DeploySourceInfo { Rel = Path.Combine("Fish", "FishCacheEngine.cs"),          Origin = "Performance-Fish", Url = "https://github.com/bbradson/Performance-Fish", License = "MPL-2.0 (c) 2023 bradson", Commit = FishCommit },
            new DeploySourceInfo { Rel = Path.Combine("Fish", "FishPatchBootstrap.cs"),       Origin = "Performance-Fish", Url = "https://github.com/bbradson/Performance-Fish", License = "MPL-2.0 (c) 2023 bradson", Commit = FishCommit },
            new DeploySourceInfo { Rel = Path.Combine("Fish", "FishCellGridOptimizations.cs"), Origin = "Performance-Fish", Url = "https://github.com/bbradson/Performance-Fish", License = "MPL-2.0 (c) 2023 bradson", Commit = FishCommit },
            new DeploySourceInfo { Rel = Path.Combine("Fish", "FishDefDatabaseCache.cs"),      Origin = "Performance-Fish", Url = "https://github.com/bbradson/Performance-Fish", License = "MPL-2.0 (c) 2023 bradson", Commit = FishCommit },
            new DeploySourceInfo { Rel = Path.Combine("Fish", "FishAccessToolsCache.cs"),      Origin = "Performance-Fish", Url = "https://github.com/bbradson/Performance-Fish", License = "MPL-2.0 (c) 2023 bradson", Commit = FishCommit },
            new DeploySourceInfo { Rel = Path.Combine("Fish", "FishDeepScannerCache.cs"),      Origin = "Performance-Fish", Url = "https://github.com/bbradson/Performance-Fish", License = "MPL-2.0 (c) 2023 bradson", Commit = FishCommit },
            new DeploySourceInfo { Rel = Path.Combine("Fish", "FishStatCache.cs"),             Origin = "Performance-Fish", Url = "https://github.com/bbradson/Performance-Fish", License = "MPL-2.0 (c) 2023 bradson", Commit = FishCommit },
            new DeploySourceInfo { Rel = Path.Combine("Fish", "FishReflectionLookupCache.cs"), Origin = "Performance-Fish", Url = "https://github.com/bbradson/Performance-Fish", License = "MPL-2.0 (c) 2023 bradson", Commit = FishCommit },
            new DeploySourceInfo { Rel = Path.Combine("Fish", "FishMicroPatches.cs"),       Origin = "Performance-Fish", Url = "https://github.com/bbradson/Performance-Fish", License = "MPL-2.0 (c) 2023 bradson", Commit = FishCommit },
            new DeploySourceInfo { Rel = Path.Combine("Fish", "FishThingDefCache.cs"),    Origin = "Performance-Fish", Url = "https://github.com/bbradson/Performance-Fish", License = "MPL-2.0 (c) 2023 bradson", Commit = FishCommit },
            new DeploySourceInfo { Rel = Path.Combine("Fish", "FishRecipeDefCache.cs"),   Origin = "Performance-Fish", Url = "https://github.com/bbradson/Performance-Fish", License = "MPL-2.0 (c) 2023 bradson", Commit = FishCommit },
            new DeploySourceInfo { Rel = Path.Combine("Fish", "FishWorldPawns.cs"),       Origin = "Performance-Fish", Url = "https://github.com/bbradson/Performance-Fish", License = "MPL-2.0 (c) 2023 bradson", Commit = FishCommit },
            new DeploySourceInfo { Rel = Path.Combine("Fish", "FishListerQueries.cs"),    Origin = "Performance-Fish", Url = "https://github.com/bbradson/Performance-Fish", License = "MPL-2.0 (c) 2023 bradson", Commit = FishCommit },
            new DeploySourceInfo { Rel = Path.Combine("Fish", "FishListerBuildings.cs"),  Origin = "Performance-Fish + Kingfisher (merged buildings index)", Url = "https://github.com/bbradson/Performance-Fish", License = "MPL-2.0 (c) 2023 bradson; MPL-2.0/MIT (Kingfisher index portion)", Commit = FishCommit + " / " + KingfisherCommit },
            new DeploySourceInfo { Rel = Path.Combine("Fish", "FishGetCompCache.cs"),    Origin = "Performance-Fish", Url = "https://github.com/bbradson/Performance-Fish", License = "MPL-2.0 (c) 2023 bradson", Commit = FishCommit },
            new DeploySourceInfo { Rel = Path.Combine("Fish", "FishHediffSetCache.cs"),   Origin = "Performance-Fish", Url = "https://github.com/bbradson/Performance-Fish", License = "MPL-2.0 (c) 2023 bradson", Commit = FishCommit },
            new DeploySourceInfo { Rel = Path.Combine("Fish", "FishImmunityMass.cs"),     Origin = "Performance-Fish", Url = "https://github.com/bbradson/Performance-Fish", License = "MPL-2.0 (c) 2023 bradson", Commit = FishCommit },
            new DeploySourceInfo { Rel = Path.Combine("Fish", "FishStorageDistrict.cs"), Origin = "Performance-Fish", Url = "https://github.com/bbradson/Performance-Fish", License = "MPL-2.0 (c) 2023 bradson", Commit = FishCommit },
            new DeploySourceInfo { Rel = Path.Combine("Fish", "FishStoreCellSearch.cs"), Origin = "Performance-Fish", Url = "https://github.com/bbradson/Performance-Fish", License = "MPL-2.0 (c) 2023 bradson", Commit = FishCommit },
            new DeploySourceInfo { Rel = Path.Combine("Fish", "FishHaulDestinationCache.cs"), Origin = "Performance-Fish", Url = "https://github.com/bbradson/Performance-Fish", License = "MPL-2.0 (c) 2023 bradson", Commit = FishCommit },
            new DeploySourceInfo { Rel = Path.Combine("Features", "ReservationDedup.cs"),      Origin = "FreePerformance",  Url = "https://github.com/BrageEvjen/FreePerformance", License = "MIT (c) 2026 Brage Evjen", Commit = FreePerformanceCommit },
            new DeploySourceInfo { Rel = Path.Combine("Features", "QuestReserveFilter.cs"),    Origin = "FreePerformance",  Url = "https://github.com/BrageEvjen/FreePerformance", License = "MIT (c) 2026 Brage Evjen", Commit = FreePerformanceCommit },
            new DeploySourceInfo { Rel = Path.Combine("Features", "PawnVersions.cs"),          Origin = "FreePerformance",  Url = "https://github.com/BrageEvjen/FreePerformance", License = "MIT (c) 2026 Brage Evjen", Commit = FreePerformanceCommit },
            new DeploySourceInfo { Rel = Path.Combine("Features", "TemperatureRangeCache.cs"), Origin = "FreePerformance",  Url = "https://github.com/BrageEvjen/FreePerformance", License = "MIT (c) 2026 Brage Evjen", Commit = FreePerformanceCommit },
            new DeploySourceInfo { Rel = Path.Combine("Features", "StatPawnCache.cs"),         Origin = "FreePerformance",  Url = "https://github.com/BrageEvjen/FreePerformance", License = "MIT (c) 2026 Brage Evjen", Commit = FreePerformanceCommit },
            new DeploySourceInfo { Rel = Path.Combine("Features", "PawnPreDrawSkip.cs"),       Origin = "FreePerformance",  Url = "https://github.com/BrageEvjen/FreePerformance", License = "MIT (c) 2026 Brage Evjen", Commit = FreePerformanceCommit },
            new DeploySourceInfo { Rel = Path.Combine("Features", "WindSwayDeferral.cs"),      Origin = "FreePerformance + PerformanceOptimizer (wind pattern)",  Url = "https://github.com/BrageEvjen/FreePerformance", License = "MIT (c) 2026 Brage Evjen", Commit = FreePerformanceCommit },
            new DeploySourceInfo { Rel = Path.Combine("Features", "AllowedToAcceptCache.cs"),   Origin = "PortablePerformance (own implementation; concept from Performance-Fish Hauling/StorageSettingsPatches)",  Url = "https://github.com/bbradson/Performance-Fish", License = "MIT (PortablePerformance)", Commit = FishCommit },
            new DeploySourceInfo { Rel = Path.Combine("Features", "PoExactCaches.cs"),               Origin = "PortablePerformance (own implementation; memo patterns from PerformanceOptimizer)",  Url = "https://github.com/Taranchuk/PerformanceOptimizer", License = "MIT (PortablePerformance adaptation; concept from PerformanceOptimizer, MIT)", Commit = PerformanceOptimizerCommit },
            new DeploySourceInfo { Rel = Path.Combine("Features", "ModularOptIns.cs"),               Origin = "PortablePerformance (own implementation; concepts from RimWorld-ModularPerformanceTweaks)",  Url = "https://github.com/Zzyxz/RimWorld-ModularPerformanceTweaks", License = "MIT (PortablePerformance adaptation; concepts from RimWorld-ModularPerformanceTweaks, MIT)", Commit = ModularCommit },
            new DeploySourceInfo { Rel = Path.Combine("Features", "ThrottleOptimizations.cs"),       Origin = "PortablePerformance (own implementation; 30t role throttle concept from PerformanceOptimizer)",  Url = "https://github.com/Taranchuk/PerformanceOptimizer", License = "MIT (PortablePerformance adaptation; concept from PerformanceOptimizer, MIT)", Commit = PerformanceOptimizerCommit },
            new DeploySourceInfo { Rel = Path.Combine("Features", "ImmunityCacheOptimization.cs"),    Origin = "Kingfisher",  Url = "https://github.com/realloon/Kingfisher", License = "MPL-2.0/MIT", Commit = KingfisherCommit },
            new DeploySourceInfo { Rel = Path.Combine("Features", "ListerThingsOptimization.cs"),     Origin = "Kingfisher",  Url = "https://github.com/realloon/Kingfisher", License = "MPL-2.0/MIT", Commit = KingfisherCommit },
            new DeploySourceInfo { Rel = Path.Combine("Features", "RefuelCandidatesOptimization.cs"), Origin = "Kingfisher",  Url = "https://github.com/realloon/Kingfisher", License = "MPL-2.0/MIT", Commit = KingfisherCommit },
        };

        // ---------- inventoryx: censo de los 11 repos de "Performance X mod" ----------
        private static readonly string XReposDir = @"D:\Juegos\Steam\stream\Performance X mod";

        private static readonly string[] XRepos =
        {
            "Axen-s-Performance-Enhancements",
            "FreePerformance",
            "Kingfisher",
            "MissileGirl",
            "Performance-Fish",
            "PerformanceOptimizer",
            "RimTurbo",
            "RimWorld-ModularPerformanceTweaks",
            "RimWorld-RuntimeGC",
            "SimplyMoreFPS",
            "YetAnotherOptimizer",
        };

        private static readonly HashSet<string> XExtensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ".cs", ".xml", ".md", ".json", ".props", ".csproj", ".sln",
            ".ps1", ".py", ".cpp", ".h", ".c", ".txt",
        };

        // Ademas de ExcludedSegments, inventoryx excluye carpetas de benchmarks
        // (segmento que contiene "bench": bench, Benchmarks, Benchmark, ...).

        private static int Main(string[] args)
        {
            try { Console.OutputEncoding = Encoding.UTF8; } catch { }

            if (args.Length == 0)
            {
                PrintUsage();
                return 1;
            }

            try
            {
                switch (args[0].ToLowerInvariant())
                {
                    case "inventory": return CmdInventory(args);
                    case "inventoryx": return CmdInventoryX(args);
                    case "status": return CmdStatus();
                    case "stop": return CmdStop();
                    case "poda": return CmdPoda();
                    case "deploy": return CmdDeploy();
                    case "sourcecopy": return CmdSourceCopy();
                    case "loadcheck": return CmdLoadCheck();
                    default:
                        Console.WriteLine("Comando desconocido: " + args[0]);
                        PrintUsage();
                        return 1;
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine("ERROR no controlado: " + ex.GetType().Name + ": " + ex.Message);
                return 1;
            }
        }

        private static void PrintUsage()
        {
            Console.WriteLine("PPTool - automatizacion de PortablePerformance (no es parte del mod).");
            Console.WriteLine("Comandos:");
            Console.WriteLine("  inventory <csvPath> <revisionsPath>  censo de **/*.cs de los 8 repos + revisiones git");
            Console.WriteLine("  inventoryx [csvPath] [revisionsPath] censo de los 11 repos de Performance X mod (defecto: documentacion\\censo\\censo_x.csv y documentacion\\censo\\revisions_x.txt)");
            Console.WriteLine("  status                              proceso del juego y bloqueo del DLL");
            Console.WriteLine("  stop                                cierra procesos del juego (RimWorld / RimWorldWin64)");
            Console.WriteLine("  poda                                borra versiones viejas de repos de referencia (informe en documentacion\\06_reportes\\poda.md)");
            Console.WriteLine("  deploy                              copia el mod (DLL + fuentes de terceros con SOURCES.md) y Harmony a Mods\\ del juego");
            Console.WriteLine("  sourcecopy                          copia *.cs (sin obj/bin) y LICENSE.MPL-2.0 al deploy, sin borrar nada");
            Console.WriteLine("  loadcheck                           lanza el juego con -savedatafolder y -mod, vigila el log real (90 s); informe en documentacion\\06_reportes\\logs\\loadcheck.txt");
        }

        // =====================================================================
        // Raiz del proyecto
        // =====================================================================

        private static string FindProjectRoot()
        {
            var starts = new List<string>();
            try { starts.Add(Directory.GetCurrentDirectory()); } catch { }
            try { starts.Add(AppContext.BaseDirectory); } catch { }

            foreach (string start in starts)
            {
                string dir;
                try { dir = Path.GetFullPath(start); } catch { continue; }
                for (int i = 0; i < 10 && dir != null; i++)
                {
                    string about = Path.Combine(dir, "About", "About.xml");
                    string sourceDir = Path.Combine(dir, "Source", "PortablePerformance");
                    if (File.Exists(about) && Directory.Exists(sourceDir)) return dir;

                    string parent = Path.GetDirectoryName(dir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
                    if (parent == null || string.Equals(parent, dir, StringComparison.OrdinalIgnoreCase)) break;
                    dir = parent;
                }
            }
            return null;
        }

        private static string RequireRoot()
        {
            string root = FindProjectRoot();
            if (root == null)
            {
                throw new InvalidOperationException(
                    "No se encontro la raiz del proyecto (se esperaba About\\About.xml y Source\\PortablePerformance). " +
                    "Ejecuta el tool desde la raiz del proyecto o un subdirectorio suyo.");
            }
            return root;
        }

        // =====================================================================
        // inventory: censo de **/*.cs de los 8 repos + revisiones git
        // =====================================================================

        private sealed class CsvRow
        {
            public string Repo;
            public string RelPath;
            public long Lines;
            public long Bytes;
        }

        private static int CmdInventory(string[] args)
        {
            if (args.Length != 3)
            {
                Console.WriteLine("uso: inventory <csvPath> <revisionsPath>");
                return 1;
            }

            string csvPath = ResolveOutPath(args[1]);
            string revPath = ResolveOutPath(args[2]);

            var rows = new List<CsvRow>();
            long totalFiles = 0, totalLines = 0, totalBytes = 0;

            Console.WriteLine("== Inventario de repos en " + ReposDir + " ==");
            foreach (string repo in Repos)
            {
                string repoDir = Path.Combine(ReposDir, repo);
                if (!Directory.Exists(repoDir))
                {
                    Console.WriteLine(repo + ": REPO NO ENCONTRADO");
                    continue;
                }

                long files = 0, lines = 0, bytes = 0;
                foreach (string file in EnumerateFilesSafe(repoDir, "*.cs"))
                {
                    string rel = Path.GetRelativePath(repoDir, file);
                    if (HasExcludedSegment(rel)) continue;

                    long lineCount;
                    try { lineCount = File.ReadAllLines(file).Length; }
                    catch (Exception ex)
                    {
                        Console.WriteLine("  [warn] no se pudo leer " + rel + ": " + ex.Message);
                        continue;
                    }

                    long size;
                    try { size = new FileInfo(file).Length; } catch { size = 0; }

                    rows.Add(new CsvRow { Repo = repo, RelPath = rel, Lines = lineCount, Bytes = size });
                    files++;
                    lines += lineCount;
                    bytes += size;
                }

                totalFiles += files;
                totalLines += lines;
                totalBytes += bytes;
                Console.WriteLine(string.Format(CultureInfo.InvariantCulture,
                    "{0}: {1} archivos .cs, {2} lineas, {3} bytes", repo, files, lines, bytes));
            }

            rows.Sort((a, b) =>
            {
                int c = string.CompareOrdinal(a.Repo, b.Repo);
                return c != 0 ? c : string.CompareOrdinal(a.RelPath, b.RelPath);
            });

            WriteCsv(csvPath, rows);

            string[] revLines = Repos.Select(r => r + "\t" + GitHead(Path.Combine(ReposDir, r))).ToArray();
            WriteAllLinesSafe(revPath, revLines);

            Console.WriteLine(string.Format(CultureInfo.InvariantCulture,
                "== TOTAL: {0} repos, {1} archivos, {2} lineas, {3} bytes ==",
                Repos.Length, totalFiles, totalLines, totalBytes));
            Console.WriteLine("CSV escrito: " + csvPath + " (" + rows.Count + " filas + encabezado)");
            Console.WriteLine("Revisions escrito: " + revPath + " (" + revLines.Length + " lineas)");
            foreach (string line in revLines) Console.WriteLine("  [rev] " + line.Replace("\t", " @ "));
            return 0;
        }

        private static void WriteCsv(string path, List<CsvRow> rows)
        {
            EnsureParentDir(path);
            using (var writer = new StreamWriter(path, false, new UTF8Encoding(false)))
            {
                writer.WriteLine("repo,relpath,lines,bytes");
                foreach (CsvRow r in rows)
                {
                    writer.WriteLine(string.Join(",",
                        CsvField(r.Repo),
                        CsvField(r.RelPath),
                        r.Lines.ToString(CultureInfo.InvariantCulture),
                        r.Bytes.ToString(CultureInfo.InvariantCulture)));
                }
            }
        }

        // =====================================================================
        // inventoryx: censo de los 11 repos de "Performance X mod" (varias
        // extensiones de texto) + revisiones git. Salidas por defecto:
        // documentacion\censo\censo_x.csv y documentacion\censo\revisions_x.txt.
        // =====================================================================

        private sealed class CsvRowX
        {
            public string Repo;
            public string RelPath;
            public string Ext;
            public long Lines;
            public long Bytes;
        }

        private static int CmdInventoryX(string[] args)
        {
            if (args.Length > 3)
            {
                Console.WriteLine("uso: inventoryx [csvPath] [revisionsPath]");
                return 1;
            }

            string root = RequireRoot();
            string csvPath = args.Length >= 2
                ? ResolveOutPath(args[1])
                : Path.Combine(root, "documentacion", "censo", "censo_x.csv");
            string revPath = args.Length >= 3
                ? ResolveOutPath(args[2])
                : Path.Combine(root, "documentacion", "censo", "revisions_x.txt");

            if (!Directory.Exists(XReposDir))
            {
                Console.WriteLine("ERROR: no existe " + XReposDir);
                return 1;
            }

            var rows = new List<CsvRowX>();
            var byExt = new Dictionary<string, long[]>(StringComparer.OrdinalIgnoreCase);
            long totalFiles = 0, totalLines = 0, totalBytes = 0;

            Console.WriteLine("== InventarioX de repos en " + XReposDir + " ==");
            foreach (string repo in XRepos)
            {
                string repoDir = Path.Combine(XReposDir, repo);
                if (!Directory.Exists(repoDir))
                {
                    Console.WriteLine(repo + ": REPO NO ENCONTRADO");
                    continue;
                }

                long files = 0, lines = 0, bytes = 0;
                foreach (string file in EnumerateFilesSafe(repoDir, "*"))
                {
                    string ext = Path.GetExtension(file);
                    if (string.IsNullOrEmpty(ext) || !XExtensions.Contains(ext)) continue;
                    ext = ext.ToLowerInvariant();

                    string rel = Path.GetRelativePath(repoDir, file);
                    if (HasExcludedSegmentX(rel)) continue;

                    long lineCount;
                    try { lineCount = File.ReadAllLines(file).Length; }
                    catch (Exception ex)
                    {
                        Console.WriteLine("  [warn] no se pudo leer " + rel + ": " + ex.Message);
                        continue;
                    }

                    long size;
                    try { size = new FileInfo(file).Length; } catch { size = 0; }

                    rows.Add(new CsvRowX { Repo = repo, RelPath = rel, Ext = ext, Lines = lineCount, Bytes = size });
                    files++;
                    lines += lineCount;
                    bytes += size;

                    long[] agg;
                    if (!byExt.TryGetValue(ext, out agg)) { agg = new long[3]; byExt[ext] = agg; }
                    agg[0]++; agg[1] += lineCount; agg[2] += size;
                }

                totalFiles += files;
                totalLines += lines;
                totalBytes += bytes;
                Console.WriteLine(string.Format(CultureInfo.InvariantCulture,
                    "{0}: {1} archivos, {2} lineas, {3} bytes", repo, files, lines, bytes));
            }

            rows.Sort((a, b) =>
            {
                int c = string.CompareOrdinal(a.Repo, b.Repo);
                return c != 0 ? c : string.CompareOrdinal(a.RelPath, b.RelPath);
            });

            WriteCsvX(csvPath, rows);

            string[] revLines = XRepos.Select(r => r + "\t" + GitHead(Path.Combine(XReposDir, r))).ToArray();
            WriteAllLinesSafe(revPath, revLines);

            Console.WriteLine(string.Format(CultureInfo.InvariantCulture,
                "== TOTAL: {0} repos, {1} archivos, {2} lineas, {3} bytes ==",
                XRepos.Length, totalFiles, totalLines, totalBytes));
            foreach (string ext in byExt.Keys.OrderBy(e => e, StringComparer.OrdinalIgnoreCase))
            {
                long[] agg = byExt[ext];
                Console.WriteLine(string.Format(CultureInfo.InvariantCulture,
                    "  [ext {0}] {1} archivos, {2} lineas, {3} bytes", ext, agg[0], agg[1], agg[2]));
            }
            Console.WriteLine("CSV escrito: " + csvPath + " (" + rows.Count + " filas + encabezado)");
            Console.WriteLine("Revisions escrito: " + revPath + " (" + revLines.Length + " lineas)");
            foreach (string line in revLines) Console.WriteLine("  [rev] " + line.Replace("\t", " @ "));
            return 0;
        }

        private static void WriteCsvX(string path, List<CsvRowX> rows)
        {
            EnsureParentDir(path);
            using (var writer = new StreamWriter(path, false, new UTF8Encoding(false)))
            {
                writer.WriteLine("repo,relpath,ext,lines,bytes");
                foreach (CsvRowX r in rows)
                {
                    writer.WriteLine(string.Join(",",
                        CsvField(r.Repo),
                        CsvField(r.RelPath),
                        CsvField(r.Ext),
                        r.Lines.ToString(CultureInfo.InvariantCulture),
                        r.Bytes.ToString(CultureInfo.InvariantCulture)));
                }
            }
        }

        /// <summary>True si la ruta relativa cae en .git/obj/bin/Assemblies/deprecated
        /// o en una carpeta de benchmarks (segmento que contiene "bench").</summary>
        private static bool HasExcludedSegmentX(string relativePath)
        {
            if (HasExcludedSegment(relativePath)) return true;
            string dirPart = Path.GetDirectoryName(relativePath);
            if (string.IsNullOrEmpty(dirPart)) return false;
            foreach (string seg in dirPart.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar))
            {
                if (seg.Length == 0) continue;
                if (seg.IndexOf("bench", StringComparison.OrdinalIgnoreCase) >= 0) return true;
            }
            return false;
        }

        private static string CsvField(string s)
        {
            if (s == null) return "";
            bool needs = s.IndexOf(',') >= 0 || s.IndexOf('"') >= 0 || s.IndexOf('\n') >= 0 || s.IndexOf('\r') >= 0;
            if (!needs) return s;
            return "\"" + s.Replace("\"", "\"\"") + "\"";
        }

        // "git" puede no estar en PATH: se prueban tambien los git del entorno portable.
        private static readonly string[] GitCandidates =
        {
            "git",
            @"D:\Juegos\Steam\stream\git\cmd\git.exe",
            @"D:\Juegos\Steam\stream\git\ucrt64\bin\git.exe",
        };

        /// <summary>Revision HEAD de un repo via "git rev-parse HEAD"; "unknown" si falla.</summary>
        private static string GitHead(string repoDir)
        {
            foreach (string gitExe in GitCandidates)
            {
                string hash = TryGitHead(gitExe, repoDir);
                if (hash != null) return hash;
            }
            return "unknown";
        }

        /// <summary>Devuelve el hash o null si este git no sirvio.</summary>
        private static string TryGitHead(string gitExe, string repoDir)
        {
            try
            {
                if (!Directory.Exists(repoDir)) return "unknown";
                var psi = new ProcessStartInfo
                {
                    FileName = gitExe,
                    WorkingDirectory = repoDir,
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true,
                };
                psi.ArgumentList.Add("rev-parse");
                psi.ArgumentList.Add("HEAD");

                using (Process p = Process.Start(psi))
                {
                    if (p == null) return null;
                    string output = p.StandardOutput.ReadToEnd();
                    _ = p.StandardError.ReadToEnd();
                    if (!p.WaitForExit(20000))
                    {
                        try { p.Kill(true); } catch { }
                        return null;
                    }
                    string hash = output.Trim();
                    if (p.ExitCode == 0 && hash.Length > 0) return hash;
                    return null;
                }
            }
            catch
            {
                return null;
            }
        }

        // =====================================================================
        // status: proceso del juego y bloqueo del DLL
        // =====================================================================

        private static int CmdStatus()
        {
            try
            {
                int rim = SafeProcessCount("RimWorld");
                int rim64 = SafeProcessCount("RimWorldWin64");
                bool running = rim > 0 || rim64 > 0;

                Console.WriteLine("[status] Proceso RimWorld: " + (rim > 0 ? "CORRIENDO (" + rim + ")" : "no"));
                Console.WriteLine("[status] Proceso RimWorldWin64: " + (rim64 > 0 ? "CORRIENDO (" + rim64 + ")" : "no"));

                string root = FindProjectRoot();
                string depDll = Path.Combine(DeployDir, "1.7", "Assemblies", "PortablePerformance.dll");
                if (root != null)
                {
                    string srcDll = Path.Combine(root, "1.7", "Assemblies", "PortablePerformance.dll");
                    Console.WriteLine("[status] DLL origen (" + srcDll + "): " + DescribeLock(srcDll));
                }
                else
                {
                    Console.WriteLine("[status] DLL origen: DESCONOCIDO (raiz del proyecto no resuelta)");
                }
                Console.WriteLine("[status] DLL deploy (" + depDll + "): " + DescribeLock(depDll));

                Console.WriteLine("[status] Conclusion: " +
                    (running ? "el juego parece estar ABIERTO" : "no hay proceso del juego corriendo") + ".");
            }
            catch (Exception ex)
            {
                Console.WriteLine("[status] ERROR: " + ex.Message);
            }
            return 0; // codigo de salida 0 siempre
        }

        private static int SafeProcessCount(string name)
        {
            try { return Process.GetProcessesByName(name).Length; } catch { return 0; }
        }

        private static string DescribeLock(string path)
        {
            if (!File.Exists(path)) return "NO EXISTE";
            try
            {
                using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None)) { }
                return "LIBRE (apertura exclusiva OK)";
            }
            catch (IOException) { return "BLOQUEADO (juego abierto?)"; }
            catch (UnauthorizedAccessException) { return "BLOQUEADO (acceso denegado)"; }
        }

        private static bool IsLocked(string path)
        {
            if (!File.Exists(path)) return false;
            try
            {
                using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None)) { }
                return false;
            }
            catch (IOException) { return true; }
            catch (UnauthorizedAccessException) { return true; }
        }

        // =====================================================================
        // stop: cierra procesos del juego (RimWorld / RimWorldWin64)
        // =====================================================================

        private enum CloseOutcome { AlreadyExited, Graceful, Killed, StillAlive }

        private static int CmdStop()
        {
            string[] names = { "RimWorld", "RimWorldWin64" };
            int found = 0, graceful = 0, killed = 0, still = 0, already = 0;

            foreach (string name in names)
            {
                Process[] procs;
                try { procs = Process.GetProcessesByName(name); }
                catch { procs = new Process[0]; }

                Console.WriteLine("[stop] procesos '" + name + "' encontrados: " +
                    procs.Length.ToString(CultureInfo.InvariantCulture));
                found += procs.Length;

                foreach (Process p in procs)
                {
                    using (p)
                    {
                        int pid;
                        try { pid = p.Id; } catch { pid = -1; }

                        CloseOutcome outcome = TryCloseProcess(p, out string note);
                        Console.WriteLine("[stop] PID " + pid.ToString(CultureInfo.InvariantCulture) +
                            " (" + name + "): " + note);

                        switch (outcome)
                        {
                            case CloseOutcome.AlreadyExited: already++; break;
                            case CloseOutcome.Graceful: graceful++; break;
                            case CloseOutcome.Killed: killed++; break;
                            default: still++; break;
                        }
                    }
                }
            }

            string verdict = found == 0
                ? "no habia proceso del juego que cerrar"
                : (still == 0 ? "juego cerrado" : "quedaron procesos vivos");
            Console.WriteLine("[stop] resumen: encontrados=" + found.ToString(CultureInfo.InvariantCulture) +
                ", CloseMainWindow=" + graceful.ToString(CultureInfo.InvariantCulture) +
                ", Kill=" + killed.ToString(CultureInfo.InvariantCulture) +
                ", yaSalidos=" + already.ToString(CultureInfo.InvariantCulture) +
                ", siguenVivos=" + still.ToString(CultureInfo.InvariantCulture) +
                " -> " + verdict);
            return still == 0 ? 0 : 1;
        }

        /// <summary>Cierra un proceso de forma amable y, si no muere, a la
        /// fuerza: CloseMainWindow con espera de hasta 6 s; si sigue vivo,
        /// Kill(entireProcessTree) + WaitForExit(8000). No toca archivos.</summary>
        private static CloseOutcome TryCloseProcess(Process p, out string note)
        {
            bool exited;
            try { exited = p.HasExited; }
            catch { exited = false; }
            if (exited)
            {
                note = "ya habia salido";
                return CloseOutcome.AlreadyExited;
            }

            bool asked = false;
            try { asked = p.CloseMainWindow(); } catch { }
            for (int i = 0; i < 12; i++)
            {
                try { if (p.HasExited) break; } catch { break; }
                Thread.Sleep(500);
            }

            try
            {
                if (p.HasExited)
                {
                    note = asked
                        ? "cerrado con CloseMainWindow (espera <= 6 s)"
                        : "salio solo durante la espera de 6 s (CloseMainWindow no aplico)";
                    return CloseOutcome.Graceful;
                }
            }
            catch { }

            try { p.Kill(true); } catch { }
            bool killed = false;
            try { killed = p.WaitForExit(8000); } catch { }
            if (killed)
            {
                note = "cerrado con Kill(entireProcessTree) + WaitForExit(8000)";
                return CloseOutcome.Killed;
            }

            note = "SIGUE VIVO tras Kill(entireProcessTree) + WaitForExit(8000)";
            return CloseOutcome.StillAlive;
        }

        // =====================================================================
        // poda: borra SOLO las rutas de versiones viejas de repos de referencia
        // =====================================================================

        private sealed class PodaTarget
        {
            public string Repo;
            public string Rel;
            public bool WholeRepo;

            public string FullPath
            {
                get { return WholeRepo ? Path.Combine(ReposDir, Repo) : Path.Combine(ReposDir, Repo, Rel); }
            }
        }

        private static readonly PodaTarget[] PodaTargets =
        {
            new PodaTarget { Repo = "Performance-Fish",        Rel = "1.4" },
            new PodaTarget { Repo = "Performance-Fish",        Rel = "1.5" },
            new PodaTarget { Repo = "PerformanceOptimizer",    Rel = "1.2" },
            new PodaTarget { Repo = "PerformanceOptimizer",    Rel = "1.3" },
            new PodaTarget { Repo = "PerformanceOptimizer",    Rel = "1.4" },
            new PodaTarget { Repo = "PerformanceOptimizer",    Rel = "1.5" },
            new PodaTarget { Repo = "MissileGirl",             Rel = "1.6" },
            new PodaTarget { Repo = "FreePerformance",         Rel = "",   WholeRepo = true },
        };

        private static int CmdPoda()
        {
            string root = RequireRoot();
            string mdPath = Path.Combine(root, "documentacion", "06_reportes", "poda.md");

            var sb = new StringBuilder();
            sb.AppendLine("# Poda de repositorios de referencia");
            sb.AppendLine();
            sb.AppendLine("Fecha: " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture));
            sb.AppendLine("Raiz de repos: " + ReposDir);
            sb.AppendLine("Destinos: solo versiones viejas listadas abajo; no se toca .git, Source, Common, About ni Defs de ningun repo.");
            sb.AppendLine();

            int deleted = 0, missing = 0, failed = 0;
            string prefix = ReposDir + Path.DirectorySeparatorChar;

            foreach (PodaTarget t in PodaTargets)
            {
                string path = t.FullPath;
                sb.AppendLine("## " + (t.WholeRepo ? t.Repo + " (repo completo)" : t.Repo + "\\" + t.Rel));
                sb.AppendLine("Ruta: " + path);

                if (!path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                {
                    sb.AppendLine("- ABORTADO por seguridad: la ruta queda fuera de " + ReposDir);
                    Console.WriteLine("[poda] ABORTADO por seguridad: " + path);
                    failed++;
                    sb.AppendLine();
                    continue;
                }

                if (!Directory.Exists(path))
                {
                    sb.AppendLine("- NO EXISTE: nada que borrar.");
                    Console.WriteLine("[poda] no existe: " + path);
                    missing++;
                    sb.AppendLine();
                    continue;
                }

                // Listado recursivo previo al borrado.
                string[] files = EnumerateFilesSafe(path, "*").ToArray();
                long bytes = 0;
                foreach (string f in files)
                {
                    try { bytes += new FileInfo(f).Length; } catch { }
                    sb.AppendLine("  - " + Path.GetRelativePath(path, f));
                }
                sb.AppendLine("- Contenido previo: " + files.Length + " archivos, " +
                    bytes.ToString(CultureInfo.InvariantCulture) + " bytes.");

                try
                {
                    // git deja los pack files como read-only: sin esto
                    // Directory.Delete falla con "Access denied".
                    ClearReadOnly(path);
                    Directory.Delete(path, true);
                    sb.AppendLine("- BORRADO OK.");
                    Console.WriteLine("[poda] borrado: " + path + " (" + files.Length + " archivos)");
                    deleted++;
                }
                catch (Exception ex)
                {
                    sb.AppendLine("- ERROR al borrar: " + ex.Message);
                    Console.WriteLine("[poda] ERROR al borrar " + path + ": " + ex.Message);
                    failed++;
                }
                sb.AppendLine();
            }

            // Conservado: nivel superior de cada repo afectado tras la poda.
            sb.AppendLine("## Conservado (contenido de nivel superior tras la poda)");
            var affected = new SortedSet<string>(PodaTargets.Select(t => t.Repo), StringComparer.Ordinal);
            foreach (string repo in affected)
            {
                string repoDir = Path.Combine(ReposDir, repo);
                if (!Directory.Exists(repoDir))
                {
                    sb.AppendLine("- " + repo + ": (repo eliminado por completo o inexistente)");
                    continue;
                }
                var entries = Directory.GetDirectories(repoDir).Select(d => Path.GetFileName(d) + "\\")
                    .Concat(Directory.GetFiles(repoDir).Select(f => Path.GetFileName(f)));
                sb.AppendLine("- " + repo + ": " + string.Join(", ", entries));
            }
            sb.AppendLine();
            sb.AppendLine("Nota: no se borraron .git, Source, Common, About ni Defs de ningun repo fuera de las rutas objetivo.");

            // Acumula corridas: no pisa el informe de ejecuciones anteriores.
            EnsureParentDir(mdPath);
            if (File.Exists(mdPath))
            {
                File.AppendAllText(mdPath,
                    Environment.NewLine + Environment.NewLine + sb.ToString(),
                    new UTF8Encoding(false));
            }
            else
            {
                File.WriteAllText(mdPath, sb.ToString(), new UTF8Encoding(false));
            }

            Console.WriteLine("[poda] resumen: " + deleted + " rutas borradas, " + missing + " inexistentes, " + failed + " fallidas.");
            Console.WriteLine("[poda] informe: " + mdPath);
            return failed == 0 ? 0 : 1;
        }

        // =====================================================================
        // deploy: copia el mod y Harmony a Mods\ del juego
        // =====================================================================

        private static int CmdDeploy()
        {
            string root = RequireRoot();

            // Guard: juego abierto o DLL bloqueado -> HARD FAIL.
            int rim = SafeProcessCount("RimWorld");
            int rim64 = SafeProcessCount("RimWorldWin64");
            string srcDll = Path.Combine(root, "1.7", "Assemblies", "PortablePerformance.dll");
            string depDll = Path.Combine(DeployDir, "1.7", "Assemblies", "PortablePerformance.dll");
            bool srcLocked = IsLocked(srcDll);
            bool depLocked = IsLocked(depDll);
            if (rim > 0 || rim64 > 0 || srcLocked || depLocked)
            {
                Console.WriteLine("HARD FAIL: no se puede deployar con el juego abierto.");
                Console.WriteLine("  proceso RimWorld=" + rim + ", RimWorldWin64=" + rim64);
                Console.WriteLine("  DLL origen: " + DescribeLock(srcDll));
                Console.WriteLine("  DLL deploy: " + DescribeLock(depDll));
                return 2;
            }

            // Origenes legales desde documentacion\05_legal (la raiz del
            // proyecto no lleva copia del notice ni de la MPL desde L10).
            string noticeSrc = Path.Combine(root, "documentacion", "05_legal", "THIRD_PARTY_NOTICES.md");
            string licenseMplSrc = Path.Combine(root, "documentacion", "05_legal", "LICENSE.MPL-2.0");

            var copies = new[]
            {
                new { Src = Path.Combine(root, "About", "About.xml"),               Dst = Path.Combine(DeployDir, "About", "About.xml") },
                new { Src = Path.Combine(root, "About", "Preview.gif"),             Dst = Path.Combine(DeployDir, "About", "Preview.gif") },
                new { Src = Path.Combine(root, "About", "Preview.png"),             Dst = Path.Combine(DeployDir, "About", "Preview.png") },
                new { Src = Path.Combine(root, "LoadFolders.xml"),                   Dst = Path.Combine(DeployDir, "LoadFolders.xml") },
                new { Src = Path.Combine(root, "LICENSE"),                           Dst = Path.Combine(DeployDir, "LICENSE") },
                new { Src = noticeSrc,                                               Dst = Path.Combine(DeployDir, "THIRD_PARTY_NOTICES.md") },
                new { Src = srcDll,                                                  Dst = depDll },
            };

            // Validar TODOS los origenes (fila fija + fuentes de terceros + la
            // MPL) ANTES de borrar el destino: si falta alguno, se lista y se
            // devuelve 3 sin tocar DeployDir.
            string modSrcRoot = Path.Combine(root, "Source", "PortablePerformance");
            var missing = new List<string>();
            foreach (var c in copies)
            {
                if (!File.Exists(c.Src)) missing.Add(c.Src);
            }
            foreach (DeploySourceInfo info in DeploySources)
            {
                string s = Path.Combine(modSrcRoot, info.Rel);
                if (!File.Exists(s)) missing.Add(s);
            }
            if (!File.Exists(licenseMplSrc)) missing.Add(licenseMplSrc);
            if (missing.Count > 0)
            {
                Console.WriteLine("DEPLOY ABORTADO: faltan " + missing.Count.ToString(CultureInfo.InvariantCulture) +
                    " origenes; el destino " + DeployDir + " queda intacto:");
                foreach (string m in missing) Console.WriteLine("  - " + m);
                return 3;
            }

            // Borrar y recrear la carpeta destino (solo tras validar origenes).
            try
            {
                if (Directory.Exists(DeployDir)) Directory.Delete(DeployDir, true);
            }
            catch (Exception ex)
            {
                Console.WriteLine("[deploy] ERROR al limpiar " + DeployDir + ": " + ex.Message);
                return 3;
            }
            Directory.CreateDirectory(DeployDir);

            int copyErrors = 0;
            foreach (var c in copies)
            {
                try
                {
                    if (!File.Exists(c.Src))
                    {
                        Console.WriteLine("[deploy] ERROR: falta el origen " + c.Src);
                        copyErrors++;
                        continue;
                    }
                    EnsureParentDir(c.Dst);
                    File.Copy(c.Src, c.Dst, true);
                    Console.WriteLine("[deploy] copiado: " + Path.GetRelativePath(DeployDir, c.Dst) +
                        " (" + new FileInfo(c.Src).Length.ToString(CultureInfo.InvariantCulture) + " bytes)");
                }
                catch (Exception ex)
                {
                    Console.WriteLine("[deploy] ERROR copiando " + c.Src + " -> " + c.Dst + ": " + ex.Message);
                    copyErrors++;
                }
            }

            // Fuentes de terceros -> 1.7\Assemblies\Source\ (antes un unico
            // Ports.cs; cada archivo derivado viaja ahora con su cabecera).
            // modSrcRoot ya se resolvio en la validacion de origenes.
            string depSrcRoot = Path.Combine(DeployDir, "1.7", "Assemblies", "Source");
            foreach (DeploySourceInfo info in DeploySources)
            {
                string s = Path.Combine(modSrcRoot, info.Rel);
                string d = Path.Combine(depSrcRoot, info.Rel);
                try
                {
                    if (!File.Exists(s))
                    {
                        Console.WriteLine("[deploy] ERROR: falta el origen " + s);
                        copyErrors++;
                        continue;
                    }
                    EnsureParentDir(d);
                    File.Copy(s, d, true);
                    Console.WriteLine("[deploy] copiado: " + Path.Combine("1.7", "Assemblies", "Source", info.Rel) +
                        " (" + new FileInfo(s).Length.ToString(CultureInfo.InvariantCulture) + " bytes)");
                }
                catch (Exception ex)
                {
                    Console.WriteLine("[deploy] ERROR copiando " + s + " -> " + d + ": " + ex.Message);
                    copyErrors++;
                }
            }

            // SOURCES.md: indice archivo -> origen/licencia/commit del arbol
            // de fuentes que viaja en el paquete.
            try
            {
                var sb = new StringBuilder();
                sb.AppendLine("# SOURCES.md - fuentes de terceros incluidas en este paquete");
                sb.AppendLine();
                sb.AppendLine("Ruta: `1.7/Assemblies/Source/`. Cada archivo viaja con su cabecera de");
                sb.AppendLine("licencia; el texto MPL-2.0 acompana al paquete como `LICENSE.MPL-2.0`.");
                sb.AppendLine();
                sb.AppendLine("| Archivo | Origen | Licencia | Commit de origen |");
                sb.AppendLine("|---|---|---|---|");
                foreach (DeploySourceInfo info in DeploySources)
                    sb.AppendLine("| " + info.Rel.Replace(Path.DirectorySeparatorChar, '/') + " | " +
                        info.Origin + " (" + info.Url + ") | " + info.License + " | `" + info.Commit + "` |");
                sb.AppendLine();
                sb.AppendLine("Los archivos de la tabla si viajan en el paquete, incluidos los Features de");
                sb.AppendLine("implementacion propia (MIT del mod, `LICENSE`). El resto de Source/ (Core,");
                sb.AppendLine("Diagnostics, UI y los Features no indexados) es MIT del propio mod y no viaja;");
                sb.AppendLine("las cabeceras de los archivos derivados conservan la atribucion de todos modos.");
                string sourcesMd = Path.Combine(depSrcRoot, "SOURCES.md");
                EnsureParentDir(sourcesMd);
                File.WriteAllText(sourcesMd, sb.ToString(), new UTF8Encoding(false));
                Console.WriteLine("[deploy] copiado: 1.7\\Assemblies\\Source\\SOURCES.md (" +
                    DeploySources.Length.ToString(CultureInfo.InvariantCulture) + " archivos indexados)");
            }
            catch (Exception ex)
            {
                Console.WriteLine("[deploy] ERROR generando SOURCES.md: " + ex.Message);
                copyErrors++;
            }

            // Licencia MPL-2.0 del paquete: texto oficial desde documentacion\
            // 05_legal (prevalidado arriba junto con el resto de origenes; las
            // cabeceras ya apuntan a https://mozilla.org/MPL/2.0/ en cada
            // archivo).
            try
            {
                string licenseDst = Path.Combine(DeployDir, "LICENSE.MPL-2.0");
                EnsureParentDir(licenseDst);
                File.Copy(licenseMplSrc, licenseDst, true);
                Console.WriteLine("[deploy] copiado: LICENSE.MPL-2.0 (" +
                    new FileInfo(licenseMplSrc).Length.ToString(CultureInfo.InvariantCulture) + " bytes)");
            }
            catch (Exception ex)
            {
                Console.WriteLine("[deploy] ERROR copiando la licencia MPL-2.0: " + ex.Message);
                copyErrors++;
            }

            // Harmony del workshop -> Mods\Harmony (borrar destino antes).
            try
            {
                if (Directory.Exists(HarmonyDeployDir)) Directory.Delete(HarmonyDeployDir, true);
                int hFiles = CopyTree(HarmonyWorkshopDir, HarmonyDeployDir);
                Console.WriteLine("[deploy] Harmony copiado a " + HarmonyDeployDir + " (" + hFiles + " archivos)");
            }
            catch (Exception ex)
            {
                Console.WriteLine("[deploy] ERROR copiando Harmony: " + ex.Message);
                copyErrors++;
            }

            // Verificacion: el destino no debe contener .git, obj, .pdb, .deps.json
            // ni Source\ (salvo el 1.7\Assemblies\Source\ que deployamos a proposito).
            var bad = new List<string>();
            bad.AddRange(VerifyTree(DeployDir, Path.Combine("1.7", "Assemblies", "Source")));
            bad.AddRange(VerifyTree(HarmonyDeployDir, null));
            if (bad.Count > 0)
            {
                Console.WriteLine("[deploy] VERIFICACION FALLIDA: contenido no deseado en destino:");
                foreach (string b in bad) Console.WriteLine("  - " + b);
            }
            else
            {
                Console.WriteLine("[deploy] verificacion OK: sin .git, obj, .pdb, .deps.json ni Source no previstos.");
            }

            // packageIds via XDocument (los usa loadcheck para el -mod).
            string ourId = ParsePackageId(Path.Combine(root, "About", "About.xml"));
            string harmonyId = ParsePackageId(Path.Combine(HarmonyWorkshopDir, "About", "About.xml"));
            Console.WriteLine("[deploy] packageId nuestro: " + (ourId ?? "(no encontrado)"));
            Console.WriteLine("[deploy] packageId Harmony: " + (harmonyId ?? "(no encontrado)"));

            if (copyErrors > 0)
            {
                Console.WriteLine("DEPLOY FALLIDO: " + copyErrors + " errores de copia.");
                return 3;
            }
            if (bad.Count > 0) return 4;

            Console.WriteLine("DEPLOY OK: " + DeployDir);
            return 0;
        }

        // =====================================================================
        // sourcecopy: incluye las fuentes MPL/MIT del mod y la licencia MPL
        // en el paquete desplegado, sin borrar nada del deploy existente
        // =====================================================================

        private static int CmdSourceCopy()
        {
            string src = @"D:\Juegos\Steam\stream\rimworld\PortablePerformance\Source\PortablePerformance";
            string dst = @"D:\Juegos\Steam\steamapps\common\RimWorld\Mods\PortablePerformance\1.7\Assemblies\Source";
            string licenseSrc = @"D:\Juegos\Steam\stream\rimworld\PortablePerformance\documentacion\05_legal\LICENSE.MPL-2.0";
            string licenseDst = Path.Combine(DeployDir, "LICENSE.MPL-2.0");

            if (!Directory.Exists(src))
            {
                Console.WriteLine("[sourcecopy] ERROR: no existe el origen " + src);
                return 1;
            }

            int copied = 0;
            int errors = 0;
            foreach (string file in EnumerateFilesSafe(src, "*.cs"))
            {
                string rel = Path.GetRelativePath(src, file);
                if (HasSegment(rel, "obj") || HasSegment(rel, "bin")) continue;
                try
                {
                    string target = Path.Combine(dst, rel);
                    EnsureParentDir(target);
                    File.Copy(file, target, true);
                    copied++;
                }
                catch (Exception ex)
                {
                    Console.WriteLine("[sourcecopy] ERROR copiando " + file + ": " + ex.Message);
                    errors++;
                }
            }

            bool licenseCopied = false;
            try
            {
                if (!File.Exists(licenseSrc))
                {
                    Console.WriteLine("[sourcecopy] ERROR: falta la licencia origen " + licenseSrc);
                    errors++;
                }
                else
                {
                    EnsureParentDir(licenseDst);
                    File.Copy(licenseSrc, licenseDst, true);
                    licenseCopied = true;
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine("[sourcecopy] ERROR copiando la licencia: " + ex.Message);
                errors++;
            }

            Console.WriteLine("[sourcecopy] copiados: " + copied.ToString(CultureInfo.InvariantCulture) +
                " archivos .cs -> " + dst);
            Console.WriteLine("[sourcecopy] licencia MPL-2.0: " + (licenseCopied ? licenseDst : "(no copiada)"));
            Console.WriteLine("[sourcecopy] destino: " + dst);
            return errors == 0 ? 0 : 1;
        }

        private static int CopyTree(string srcRoot, string dstRoot)
        {
            if (!Directory.Exists(srcRoot)) throw new DirectoryNotFoundException("No existe " + srcRoot);
            Directory.CreateDirectory(dstRoot);
            int count = 0;
            foreach (string f in EnumerateFilesSafe(srcRoot, "*"))
            {
                string rel = Path.GetRelativePath(srcRoot, f);
                string dst = Path.Combine(dstRoot, rel);
                EnsureParentDir(dst);
                File.Copy(f, dst, true);
                count++;
            }
            return count;
        }

        /// <summary>Archivos no deseados en el destino: .git/obj, .pdb, .deps.json
        /// y cualquier carpeta Source salvo las que caen bajo sourceAllowDir
        /// (prefijo relativo completo, p.ej. "1.7\Assemblies\Source"); null = no
        /// se permite carpeta Source alguna.</summary>
        private static List<string> VerifyTree(string treeRoot, string sourceAllowDir)
        {
            var bad = new List<string>();
            if (!Directory.Exists(treeRoot)) return bad;
            string allowDir = sourceAllowDir != null
                ? sourceAllowDir.Replace('/', Path.DirectorySeparatorChar).ToLowerInvariant() + Path.DirectorySeparatorChar
                : null;

            foreach (string f in EnumerateFilesSafe(treeRoot, "*"))
            {
                string rel = Path.GetRelativePath(treeRoot, f);
                string low = rel.ToLowerInvariant();
                bool violation = false;

                if (HasSegment(rel, ".git") || HasSegment(rel, "obj")) violation = true;
                if (low.EndsWith(".pdb", StringComparison.Ordinal)) violation = true;
                if (low.EndsWith(".deps.json", StringComparison.Ordinal)) violation = true;
                if (HasSegment(rel, "Source")
                    && (allowDir == null || !low.StartsWith(allowDir, StringComparison.Ordinal))) violation = true;

                if (violation) bad.Add(Path.Combine(treeRoot, rel));
            }
            return bad;
        }

        private static string ParsePackageId(string aboutXml)
        {
            try
            {
                XDocument doc = XDocument.Load(aboutXml);
                string v = doc.Root?.Element("packageId")?.Value?.Trim();
                return string.IsNullOrEmpty(v) ? null : v;
            }
            catch
            {
                return null;
            }
        }

        // =====================================================================
        // loadcheck: lanza el juego con -savedatafolder y -mod, vigila el log
        // real (gamedata o LocalLow) con deadline duro de 90 s
        // =====================================================================

        private static int CmdLoadCheck()
        {
            string root = RequireRoot();
            string logDir = Path.Combine(GameDataDir, "Logs");
            string log = Path.Combine(logDir, "Player.log"); // ruta pedida para la evidencia
            string prev = log + ".prev";

            // RimWorld 1.7 (Waylith) escribe su Player.log real en LocalLow
            // aunque se pase -savedatafolder: se vigilan las dos rutas.
            string localLowLog = Path.GetFullPath(Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "..", "LocalLow", "Ludeon Studios", "RimWorld by Ludeon Studios", "Logs", "Player.log"));
            string localLowPrev = localLowLog + ".prev";
            Console.WriteLine("[loadcheck] candidatos de log: " + log + " | " + localLowLog);

            // 0. Guard: no lanzar un segundo juego si ya hay uno abierto.
            int rim = SafeProcessCount("RimWorld");
            int rim64 = SafeProcessCount("RimWorldWin64");
            if (rim > 0 || rim64 > 0)
            {
                Console.WriteLine("HARD FAIL: ya hay un proceso del juego abierto " +
                    "(RimWorld=" + rim + ", RimWorldWin64=" + rim64 + "); ejecuta primero 'stop'.");
                return 2;
            }

            // 1. Rotar a .prev ambos logs previos si existen.
            string rotateError = RotateToPrev(log, prev);
            if (rotateError == null) rotateError = RotateToPrev(localLowLog, localLowPrev);
            if (rotateError != null)
            {
                Console.WriteLine("[loadcheck] ERROR rotando logs: " + rotateError);
                return 2;
            }
            if (File.Exists(prev)) Console.WriteLine("[loadcheck] rotado: " + prev);
            if (File.Exists(localLowPrev)) Console.WriteLine("[loadcheck] rotado: " + localLowPrev);

            // 2. Exe del juego: esta instalacion (motor Waylith) usa RimWorld.exe;
            //    RimWorldWin64.exe queda como fallback del nombre clasico.
            string exe = Path.Combine(GameDir, "RimWorld.exe");
            if (!File.Exists(exe))
            {
                string alt = Path.Combine(GameDir, "RimWorldWin64.exe");
                if (File.Exists(alt))
                {
                    exe = alt;
                    Console.WriteLine("[loadcheck] aviso: no existe RimWorld.exe; se usa " + exe);
                }
                else
                {
                    Console.WriteLine("[loadcheck] ERROR: no se encontro RimWorld.exe ni RimWorldWin64.exe en " + GameDir);
                    return 2;
                }
            }

            // 3. IDs parseados de los About.xml (mismo helper que deploy);
            //    el nuestro se usa con su casing exacto (Local.PortablePerformance).
            string harmonyId = ParsePackageId(Path.Combine(HarmonyWorkshopDir, "About", "About.xml")) ?? "brrainz.harmony";
            string ourId = ParsePackageId(Path.Combine(root, "About", "About.xml")) ?? "Local.PortablePerformance";
            string modList = string.Join(",",
                harmonyId,
                "ludeon.rimworld",
                "ludeon.rimworld.ideology",
                "ludeon.rimworld.biotech",
                ourId);
            string savedataArg = "-savedatafolder=" + GameDataDir;
            string modArg = "-mod=" + modList;

            // 4. Lanzar el juego.
            var psi = new ProcessStartInfo { FileName = exe, UseShellExecute = false };
            psi.ArgumentList.Add(savedataArg);
            psi.ArgumentList.Add(modArg);

            Process proc;
            try { proc = Process.Start(psi); }
            catch (Exception ex)
            {
                Console.WriteLine("[loadcheck] ERROR lanzando " + exe + ": " + ex.Message);
                return 2;
            }
            if (proc == null)
            {
                Console.WriteLine("[loadcheck] ERROR: Process.Start devolvio null.");
                return 2;
            }

            Console.WriteLine("[loadcheck] lanzado PID " + proc.Id.ToString(CultureInfo.InvariantCulture) + ": " + exe);
            Console.WriteLine("[loadcheck] args: " + savedataArg + " " + modArg);

            // 5. Poll cada 1 s con deadline duro de 90 s; si sale el proceso ->
            //    crash. El log "vivo" es el primero que exista y se haya
            //    modificado tras startUtc entre gamedata y LocalLow; si ambos,
            //    gana el que contenga la marca del mod o, si ninguno la tiene,
            //    el mas reciente. Con marca se esperan 20 s y se cierra.
            DateTime startUtc = DateTime.UtcNow;
            DateTime hardDeadline = startUtc.AddSeconds(90);
            bool markerFound = false;
            DateTime markerUtc = default(DateTime);
            bool exitedEarly = false;
            string aliveLog = null;

            while (true)
            {
                if (proc.HasExited) { exitedEarly = true; break; }

                string current = PickAliveLog(log, localLowLog, startUtc);
                if (current != null)
                {
                    if (!string.Equals(aliveLog, current, StringComparison.OrdinalIgnoreCase))
                    {
                        aliveLog = current;
                        Console.WriteLine("[loadcheck] log vivo (a los " +
                            ((int)(DateTime.UtcNow - startUtc).TotalSeconds).ToString(CultureInfo.InvariantCulture) +
                            " s): " + current);
                    }
                    if (!markerFound && FileContainsAnyNoCase(current, "Portable Performance", "PortablePerformance"))
                    {
                        markerFound = true;
                        markerUtc = DateTime.UtcNow;
                        Console.WriteLine("[loadcheck] marca del mod detectada a los " +
                            ((int)(markerUtc - startUtc).TotalSeconds).ToString(CultureInfo.InvariantCulture) +
                            " s en " + current + "; esperando 20 s y cerrando.");
                    }
                }

                // La marca da 20 s de gracia; el deadline duro de 90 s manda.
                DateTime stopAt = markerFound ? markerUtc.AddSeconds(20) : hardDeadline;
                if (stopAt > hardDeadline) stopAt = hardDeadline;
                if (DateTime.UtcNow >= stopAt) break;
                Thread.Sleep(1000);
            }

            string outcome;
            if (exitedEarly)
            {
                outcome = "CRASH: el proceso salio solo a los " +
                    ((int)(DateTime.UtcNow - startUtc).TotalSeconds).ToString(CultureInfo.InvariantCulture) +
                    " s (exit code " + SafeExitCode(proc).ToString(CultureInfo.InvariantCulture) + ").";
            }
            else if (!markerFound)
            {
                outcome = "TIMEOUT: sin marca del mod tras " +
                    ((int)(DateTime.UtcNow - startUtc).TotalSeconds).ToString(CultureInfo.InvariantCulture) +
                    " s (deadline duro 90 s); se cierra el juego.";
            }
            else
            {
                outcome = "OK: marca del mod presente en el log vivo.";
            }
            Console.WriteLine("[loadcheck] " + outcome);

            // 6. Cierre del juego: mismo protocolo que 'stop' (CloseMainWindow
            //    <= 6 s y, si no, Kill(entireProcessTree) + WaitForExit(8000)).
            string closeNote = "sin cierre necesario (el proceso ya salio)";
            if (!exitedEarly) _ = TryCloseProcess(proc, out closeNote);
            Console.WriteLine("[loadcheck] cierre: " + closeNote);

            // 7. Log vivo final y copia de la evidencia a gamedata\Logs\Player.log.
            string finalLog = PickAliveLog(log, localLowLog, startUtc) ?? aliveLog;
            string evidenceNote;
            if (finalLog == null)
            {
                evidenceNote = "SIN LOG VIVO: ni " + log + " ni " + localLowLog +
                    " se crearon o modificaron tras el lanzamiento.";
            }
            else if (string.Equals(finalLog, log, StringComparison.OrdinalIgnoreCase))
            {
                evidenceNote = "el log vivo ya esta en la ruta pedida: " + log;
            }
            else
            {
                try
                {
                    EnsureParentDir(log);
                    File.Copy(finalLog, log, true);
                    evidenceNote = "copiado " + finalLog + " -> " + log;
                }
                catch (Exception ex)
                {
                    evidenceNote = "ERROR copiando " + finalLog + " -> " + log + ": " + ex.Message;
                }
            }
            Console.WriteLine("[loadcheck] evidencia: " + evidenceNote);

            // 8. Informe en documentacion\06_reportes\logs\loadcheck.txt
            //    (antes planes\logs\; esa carpeta ya no debe recrearse).
            string readFrom = finalLog != null ? finalLog : log;
            string reportPath = Path.Combine(root, "documentacion", "06_reportes", "logs", "loadcheck.txt");
            var sb = new StringBuilder();
            sb.AppendLine("== Load check ==");
            sb.AppendLine("Fecha: " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture));
            sb.AppendLine("PID: " + proc.Id.ToString(CultureInfo.InvariantCulture));
            sb.AppendLine("Exe: " + exe);
            sb.AppendLine("Args: " + savedataArg + " " + modArg);
            sb.AppendLine("Poll: 1 s; deadline duro: 90 s; gracia tras marca: 20 s");
            sb.AppendLine("Log vivo: " + (finalLog ?? "(ninguno)"));
            sb.AppendLine("Resultado: " + outcome);
            sb.AppendLine("Cierre: " + closeNote);
            sb.AppendLine("Evidencia: " + evidenceNote);
            sb.AppendLine();

            sb.AppendLine("== Lineas relevantes del log (" + readFrom + ") ==");
            var matched = new List<string>();
            var tail = new List<string>();
            try
            {
                string[] all = ReadAllLinesShared(readFrom);
                var rx = new Regex(
                    "Portable Performance|PortablePerformance|Harmony|Exception|ERROR|Mods loaded|Active Mods",
                    RegexOptions.IgnoreCase);
                foreach (string line in all)
                {
                    if (rx.IsMatch(line)) matched.Add(line);
                }
                tail.AddRange(all.Skip(Math.Max(0, all.Length - 60)));
            }
            catch (Exception ex)
            {
                sb.AppendLine("(no se pudo leer " + readFrom + ": " + ex.Message + ")");
            }
            foreach (string m in matched) sb.AppendLine(m);
            if (matched.Count == 0) sb.AppendLine("(sin coincidencias)");

            sb.AppendLine();
            sb.AppendLine("== Ultimas 60 lineas del log ==");
            foreach (string t in tail) sb.AppendLine(t);
            if (tail.Count == 0) sb.AppendLine("(log vacio o inexistente)");

            EnsureParentDir(reportPath);
            File.WriteAllText(reportPath, sb.ToString(), new UTF8Encoding(false));

            Console.WriteLine("[loadcheck] informe: " + reportPath);
            Console.WriteLine("[loadcheck] resumen: marker=" + (markerFound ? "SI" : "NO") +
                ", crash=" + (exitedEarly ? "SI" : "NO") + ", lineas relevantes=" + matched.Count +
                ", total=" + ((int)(DateTime.UtcNow - startUtc).TotalSeconds).ToString(CultureInfo.InvariantCulture) + " s");

            return exitedEarly ? 2 : (markerFound ? 0 : 1);
        }

        /// <summary>Mueve un log existente a su .prev (borra el .prev anterior).
        /// Devuelve null si OK o el mensaje de error.</summary>
        private static string RotateToPrev(string logPath, string prevPath)
        {
            try
            {
                if (!File.Exists(logPath)) return null;
                if (File.Exists(prevPath)) File.Delete(prevPath);
                File.Move(logPath, prevPath);
                return null;
            }
            catch (Exception ex)
            {
                return ex.Message + " (" + logPath + ")";
            }
        }

        /// <summary>El log "vivo" entre dos candidatos: el primero que exista
        /// y se haya modificado tras startUtc; si ambos, el que contenga la
        /// marca del mod o, si ninguno la tiene, el mas reciente. Null si
        /// ninguno califica.</summary>
        private static string PickAliveLog(string a, string b, DateTime startUtc)
        {
            bool aAlive = IsLogAlive(a, startUtc);
            bool bAlive = IsLogAlive(b, startUtc);
            if (aAlive && !bAlive) return a;
            if (bAlive && !aAlive) return b;
            if (!aAlive) return null; // ninguno vivo

            bool aMark = FileContainsAnyNoCase(a, "Portable Performance", "PortablePerformance");
            bool bMark = FileContainsAnyNoCase(b, "Portable Performance", "PortablePerformance");
            if (aMark != bMark) return aMark ? a : b;
            return SafeLastWriteUtc(a) >= SafeLastWriteUtc(b) ? a : b;
        }

        /// <summary>True si el log existe y fue modificado en/tras startUtc.</summary>
        private static bool IsLogAlive(string path, DateTime startUtc)
        {
            try { return File.Exists(path) && File.GetLastWriteTimeUtc(path) >= startUtc; }
            catch { return false; }
        }

        private static DateTime SafeLastWriteUtc(string path)
        {
            try { return File.GetLastWriteTimeUtc(path); }
            catch { return DateTime.MinValue; }
        }

        // =====================================================================
        // Helpers comunes
        // =====================================================================

        /// <summary>Enumera archivos de forma recursiva sin reventar ante errores de acceso.</summary>
        private static IEnumerable<string> EnumerateFilesSafe(string root, string pattern)
        {
            var stack = new Stack<string>();
            stack.Push(root);
            while (stack.Count > 0)
            {
                string dir = stack.Pop();
                string[] files = null;
                string[] dirs = null;
                try { files = Directory.GetFiles(dir, pattern); } catch { }
                try { dirs = Directory.GetDirectories(dir); } catch { }
                if (files != null)
                {
                    foreach (string f in files) yield return f;
                }
                if (dirs != null)
                {
                    foreach (string d in dirs) stack.Push(d);
                }
            }
        }

        /// <summary>True si alguna carpeta de la ruta relativa es .git/obj/bin/Assemblies/deprecated.</summary>
        private static bool HasExcludedSegment(string relativePath)
        {
            string dirPart = Path.GetDirectoryName(relativePath);
            if (string.IsNullOrEmpty(dirPart)) return false;
            foreach (string seg in dirPart.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar))
            {
                if (seg.Length == 0) continue;
                foreach (string ex in ExcludedSegments)
                {
                    if (string.Equals(seg, ex, StringComparison.OrdinalIgnoreCase)) return true;
                }
            }
            return false;
        }

        private static bool HasSegment(string relativePath, string name)
        {
            string dirPart = Path.GetDirectoryName(relativePath);
            if (string.IsNullOrEmpty(dirPart)) return false;
            foreach (string seg in dirPart.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar))
            {
                if (string.Equals(seg, name, StringComparison.OrdinalIgnoreCase)) return true;
            }
            return false;
        }

        private static string ResolveOutPath(string p)
        {
            return Path.IsPathRooted(p)
                ? Path.GetFullPath(p)
                : Path.GetFullPath(Path.Combine(Directory.GetCurrentDirectory(), p));
        }

        private static void EnsureParentDir(string path)
        {
            string dir = Path.GetDirectoryName(Path.GetFullPath(path));
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        }

        private static void WriteAllLinesSafe(string path, string[] lines)
        {
            EnsureParentDir(path);
            File.WriteAllLines(path, lines, new UTF8Encoding(false));
        }

        /// <summary>Quita el atributo ReadOnly de los archivos bajo root (git deja
        /// los pack files read-only y Directory.Delete falla con acceso denegado).</summary>
        private static void ClearReadOnly(string root)
        {
            if (!Directory.Exists(root)) return;
            foreach (string f in EnumerateFilesSafe(root, "*"))
            {
                try
                {
                    FileAttributes attr = File.GetAttributes(f);
                    if ((attr & FileAttributes.ReadOnly) != 0)
                    {
                        File.SetAttributes(f, attr & ~FileAttributes.ReadOnly);
                    }
                }
                catch { }
            }
        }

        /// <summary>Lee todas las lineas permitiendo escritura concurrente (log del juego).</summary>
        private static string[] ReadAllLinesShared(string path)
        {
            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            using (var sr = new StreamReader(fs, Encoding.UTF8, true))
            {
                var lines = new List<string>();
                string line;
                while ((line = sr.ReadLine()) != null) lines.Add(line);
                return lines.ToArray();
            }
        }

        private static bool FileContainsAnyNoCase(string path, string a, string b)
        {
            try
            {
                using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                using (var sr = new StreamReader(fs, Encoding.UTF8, true))
                {
                    string content = sr.ReadToEnd();
                    return content.Contains(a, StringComparison.OrdinalIgnoreCase)
                        || content.Contains(b, StringComparison.OrdinalIgnoreCase);
                }
            }
            catch
            {
                return false;
            }
        }

        private static int SafeExitCode(Process p)
        {
            try { return p.HasExited ? p.ExitCode : -1; } catch { return -1; }
        }
    }
}
