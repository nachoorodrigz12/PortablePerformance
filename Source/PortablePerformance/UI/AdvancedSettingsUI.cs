using System.Collections.Generic;
using UnityEngine;
using Verse;

namespace PortablePerformance;

internal sealed class AdvancedSettingsWindow : Window
{
    private Vector2 scroll;
    public override Vector2 InitialSize => new Vector2(680f, 560f);

    public AdvancedSettingsWindow()
    {
        doCloseButton = true;
        doCloseX = true;
        absorbInputAroundWindow = true;
        // Snapshot de apertura (si la ventana principal no lo capturo ya);
        // al cerrar se compara y se aplica una sola vez, diferido.
        PortablePerformanceMod.CaptureOpenSnapshotIfNeeded();
    }

    public override void PostClose()
    {
        base.PostClose();
        PortablePerformanceMod.QueueRefreshIfSettingsChanged();
    }

    public override void DoWindowContents(Rect inRect)
    {
        var settings = PortablePerformanceMod.Settings;
        if (settings == null) return;
        // +110f: boton de reset, cabeceras de grupo (Recomendado / Avanzado y huecos).
        var view = new Rect(0f, 0f, inRect.width - 20f, OptimizationCatalog.All.Count * 62f + 170f);
        Widgets.BeginScrollView(inRect, ref scroll, view);
        var listing = new Listing_Standard();
        listing.Begin(view);
        // Mismo reset compartido que la ventana principal; arriba de todo
        // para que quede alcanzable tambien con el master avanzado apagado.
        if (listing.ButtonText("Restablecer configuración recomendada"))
            PortablePerformanceMod.ResetToRecommended();
        listing.Gap();
        bool master = settings.EnableAdvancedOptimizations;
        listing.CheckboxLabeled("Enable advanced optimizations", ref master, "Master switch for all advanced optimizations.");
        if (master != settings.EnableAdvancedOptimizations)
        {
            settings.EnableAdvancedOptimizations = master;
            settings.Write();
            // Sin refresco por clic: diferido al cierre (PostClose).
        }
        if (!master)
        {
            listing.Label("Advanced optimizations are disabled.");
            listing.End();
            Widgets.EndScrollView();
            return;
        }
        bool changed = false;
        // Configuracion recomendada por defecto: primero las features con
        // DefaultOn=true (Recomendado) y despues las DefaultOn=false
        // (Avanzado, incluye la llave maestra `purepatcher`). El agrupado
        // usa el default de la feature, no el toggle guardado del usuario.
        void DrawGroup(bool wantDefaultOn, string header)
        {
            listing.Label(header);
            listing.Gap(4f);
            foreach (var def in OptimizationCatalog.All)
            {
                if (def.DefaultOn != wantDefaultOn)
                    continue;
                bool current = settings.GetAdvanced(def.Key, def.DefaultOn);
                bool value = current;
                listing.CheckboxLabeled(def.Label, ref value, def.Description);
                if (value != current)
                {
                    settings.SetAdvanced(def.Key, value);
                    changed = true;
                }
                listing.Gap(2f);
            }
            listing.Gap(8f);
        }

        DrawGroup(wantDefaultOn: true, "Recomendado (encendido por defecto)");
        DrawGroup(wantDefaultOn: false, "Avanzado (apagado por defecto)");
        listing.End();
        Widgets.EndScrollView();
        if (changed)
        {
            // Persiste ya; la aplicacion de parches va diferida al cierre
            // (PostClose -> QueueRefreshIfSettingsChanged), una sola vez.
            settings.Write();
        }
    }
}

internal static class AdvancedSettingsUI
{
    internal static void DrawButton(Listing_Standard listing)
    {
        if (OptimizationCatalog.All.Count == 0) return;
        if (listing.ButtonText("Advanced optimizations (" + OptimizationCatalog.All.Count + ")"))
            Find.WindowStack.Add(new AdvancedSettingsWindow());
    }
}
