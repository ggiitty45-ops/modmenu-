using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using System.Runtime.CompilerServices;
using Engine;
using GameEntitySystem;
using HarmonyLib;

namespace Game
{
    // ------------------------------------------------------------------
    // Loader: registers the Harmony patch below and writes a line to the
    // game log so you can confirm the mod was loaded.
    // ------------------------------------------------------------------
    public class ModMenuLoader : ModLoader
    {
        public override void __ModInitialize()
        {
            ModsManager.RegisterHook("OnLoadingFinished", this, 1);
            new Harmony("com.user.modmenu").PatchAll(typeof(ModMenuLoader).Assembly);
        }

        public override void OnLoadingFinished(List<Action> actions)
        {
            Log.Information("[ModMenu] loaded");
        }
    }

    // ------------------------------------------------------------------
    // After every ComponentPlayer.Update, make sure that player has the
    // "MOD" launcher button on its HUD (added once per player).
    // ------------------------------------------------------------------
    [HarmonyPatch(typeof(ComponentPlayer), nameof(ComponentPlayer.Update))]
    public static class ModMenuPlayerPatch
    {
        static readonly ConditionalWeakTable<ComponentPlayer, ModMenuLauncher> s_launchers =
            new ConditionalWeakTable<ComponentPlayer, ModMenuLauncher>();

        [HarmonyPostfix]
        public static void Postfix(ComponentPlayer __instance)
        {
            if (__instance == null) return;
            if (s_launchers.TryGetValue(__instance, out ModMenuLauncher _)) return;

            ContainerWidget gui = __instance.GuiWidget;
            if (gui == null) return;

            ModMenuLauncher launcher = new ModMenuLauncher(__instance);
            gui.AddChildren(launcher);
            s_launchers.Add(__instance, launcher);
        }
    }

    // ------------------------------------------------------------------
    // Reflection helpers. Used for game values whose exact member names
    // are not guaranteed, so a wrong name never breaks compilation.
    // ------------------------------------------------------------------
    public static class Rf
    {
        const BindingFlags Flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        static readonly HashSet<string> s_warned = new HashSet<string>();

        public static Component FindComponent(ComponentPlayer player, string typeName)
        {
            foreach (Component component in player.Entity.Components)
            {
                for (Type type = component.GetType(); type != null; type = type.BaseType)
                {
                    if (type.Name == typeName) return component;
                }
            }
            return null;
        }

        public static bool HasMember(object target, string name)
        {
            if (target == null) return false;
            try
            {
                Type type = target.GetType();
                return type.GetProperty(name, Flags) != null || type.GetField(name, Flags) != null;
            }
            catch (Exception) { return false; }
        }

        public static object Get(object target, string name)
        {
            if (target == null) return null;
            try
            {
                Type type = target.GetType();
                PropertyInfo property = type.GetProperty(name, Flags);
                if (property != null && property.CanRead) return property.GetValue(target);
                FieldInfo field = type.GetField(name, Flags);
                if (field != null) return field.GetValue(target);
            }
            catch (Exception) { }
            return null;
        }

        public static bool Set(object target, string name, object value)
        {
            if (target == null) return false;
            try
            {
                Type type = target.GetType();
                PropertyInfo property = type.GetProperty(name, Flags);
                if (property != null && property.CanWrite)
                {
                    property.SetValue(target, Convert(value, property.PropertyType));
                    return true;
                }
                FieldInfo field = type.GetField(name, Flags);
                if (field != null)
                {
                    field.SetValue(target, Convert(value, field.FieldType));
                    return true;
                }
            }
            catch (Exception e)
            {
                if (s_warned.Add(name))
                    Log.Warning("[ModMenu] could not set '" + name + "': " + e.Message);
            }
            return false;
        }

        static object Convert(object value, Type type)
        {
            Type real = Nullable.GetUnderlyingType(type) ?? type;
            if (value != null && real.IsInstanceOfType(value)) return value;
            return System.Convert.ChangeType(value, real);
        }

        // Lists members whose name contains the text (for the diagnostics line).
        public static string ListMembers(object target, string contains)
        {
            if (target == null) return "-";
            List<string> names = new List<string>();
            try
            {
                Type type = target.GetType();
                foreach (PropertyInfo p in type.GetProperties(Flags))
                    if (p.Name.IndexOf(contains, StringComparison.OrdinalIgnoreCase) >= 0) names.Add(p.Name);
                foreach (FieldInfo f in type.GetFields(Flags))
                    if (f.Name.IndexOf(contains, StringComparison.OrdinalIgnoreCase) >= 0) names.Add(f.Name);
            }
            catch (Exception) { }
            return names.Count == 0 ? "-" : string.Join(", ", names);
        }
    }

    // ------------------------------------------------------------------
    // Standard English font for the menu (Assets/Fonts/ModMenuFont.*).
    // The Thai language mod replaces the game's main font with a decorative
    // one, so English text is drawn with our own plain font instead. Text
    // that contains non-ASCII characters (for example Thai item names) keeps
    // the game's normal font, because our font only has English letters.
    // ------------------------------------------------------------------
    public static class UiFont
    {
        const string FontName = "Fonts/ModMenuFont";

        class Holder { public object Font; }

        static readonly ConditionalWeakTable<object, Holder> s_defaults = new ConditionalWeakTable<object, Holder>();
        static readonly HashSet<string> s_missing = new HashSet<string>();
        static object s_font;
        static bool s_loaded;

        static object Font
        {
            get
            {
                if (!s_loaded)
                {
                    s_loaded = true;
                    s_font = LoadFont();
                    Log.Information("[ModMenu] English font: " + (s_font != null ? "loaded" : "not available, using the game font"));
                }
                return s_font;
            }
        }

        static object LoadFont()
        {
            List<Type> holders = new List<Type>();
            foreach (Assembly assembly in new[] { typeof(ComponentPlayer).Assembly, typeof(Engine.Media.BitmapFont).Assembly })
            {
                Type[] types;
                try { types = assembly.GetTypes(); }
                catch (ReflectionTypeLoadException e) { types = e.Types; }
                catch (Exception) { continue; }
                foreach (Type type in types)
                {
                    if (type != null && (type.Name == "ContentCache" || type.Name == "ContentManager")) holders.Add(type);
                }
            }

            foreach (Type holder in holders)
            {
                foreach (MethodInfo method in holder.GetMethods(BindingFlags.Public | BindingFlags.Static))
                {
                    if (method.Name != "Get" || !method.IsGenericMethodDefinition) continue;
                    ParameterInfo[] parameters = method.GetParameters();
                    if (parameters.Length == 0 || parameters[0].ParameterType != typeof(string)) continue;

                    bool others = true;
                    for (int i = 1; i < parameters.Length; i++) if (!parameters[i].IsOptional) others = false;
                    if (!others) continue;

                    try
                    {
                        object[] args = new object[parameters.Length];
                        args[0] = FontName;
                        for (int i = 1; i < args.Length; i++) args[i] = Type.Missing;
                        object font = method.MakeGenericMethod(typeof(Engine.Media.BitmapFont)).Invoke(null, args);
                        if (font != null) return font;
                    }
                    catch (Exception e)
                    {
                        Log.Warning("[ModMenu] font load via " + holder.Name + " failed: " + (e.InnerException ?? e).Message);
                    }
                }
            }
            return null;
        }

        static bool IsAscii(string text)
        {
            if (text == null) return true;
            foreach (char c in text) if (c > 126) return false;
            return true;
        }

        static object DefaultOf(object widget)
        {
            if (!s_defaults.TryGetValue(widget, out Holder holder))
            {
                holder = new Holder { Font = Rf.Get(widget, "Font") };
                s_defaults.Add(widget, holder);
            }
            return holder.Font;
        }

        // Use our font when the text is plain English, the game font otherwise.
        public static void Fit(object widget, string text)
        {
            object font = Font;
            if (font == null || widget == null) return;
            if (!Rf.HasMember(widget, "Font"))
            {
                if (s_missing.Add(widget.GetType().Name))
                    Log.Information("[ModMenu] " + widget.GetType().Name + " has no Font property");
                return;
            }
            object fallback = DefaultOf(widget);
            Rf.Set(widget, "Font", IsAscii(text) ? font : (fallback ?? font));
        }

        // Applies the font to every label and button under a widget.
        public static void ApplyTree(object root, HashSet<object> keepDefault)
        {
            if (root == null || Font == null) return;
            if (keepDefault != null && keepDefault.Contains(root)) return;

            string typeName = root.GetType().Name;
            if (typeName == "LabelWidget" || typeName == "BevelledButtonWidget" || typeName == "ButtonWidget")
                Fit(root, Rf.Get(root, "Text") as string);

            IEnumerable children = Rf.Get(root, "Children") as IEnumerable;
            if (children == null) return;
            List<object> snapshot = new List<object>();
            foreach (object child in children) snapshot.Add(child);
            foreach (object child in snapshot) ApplyTree(child, keepDefault);
        }
    }

    // ------------------------------------------------------------------
    // The "MOD" button next to the crouch button (right side of screen).
    // It also applies the cheat toggles every frame.
    // ------------------------------------------------------------------
    public class ModMenuLauncher : CanvasWidget
    {
        // If the button overlaps another button, change these two numbers.
        const float TopOffset = 190f;
        const float SideOffset = 0f;

        public bool LockHealth;
        public bool LockFood;
        public bool Fly;
        public double? LevelLock;
        public readonly List<VarFrozen> Frozen = new List<VarFrozen>();
        public Vector3? SavedSpot;

        public readonly ComponentPlayer Player;
        readonly BevelledButtonWidget m_button;

        bool m_cached;
        Component m_health;
        Component m_vitals;
        Component m_locomotion;
        bool m_flyWasOn;

        object m_levelTarget;
        string m_levelMember;
        bool m_levelSearched;

        public ModMenuLauncher(ComponentPlayer player)
        {
            Player = player;
            Size = new Vector2(82f, 46f);
            HorizontalAlignment = WidgetAlignment.Far;
            VerticalAlignment = WidgetAlignment.Near;
            Margin = new Vector2(SideOffset, TopOffset);

            m_button = new BevelledButtonWidget { Text = "MOD", Size = new Vector2(82f, 46f) };
            AddChildren(m_button);
            UiFont.ApplyTree(this, null);
        }

        // Finds where the game keeps the player's level (searched once).
        public bool TryGetLevelMember(out object target, out string member)
        {
            if (!m_levelSearched)
            {
                m_levelSearched = true;
                object[] targets =
                {
                    Rf.Get(Player, "PlayerData"),
                    Rf.FindComponent(Player, "ComponentLevel"),
                    Rf.Get(Player, "PlayerStats")
                };
                string[] names = { "Level", "LevelOverride", "ExperienceLevel", "m_level" };
                foreach (object candidate in targets)
                {
                    foreach (string name in names)
                    {
                        if (Rf.HasMember(candidate, name))
                        {
                            m_levelTarget = candidate;
                            m_levelMember = name;
                            break;
                        }
                    }
                    if (m_levelTarget != null) break;
                }
                if (m_levelTarget == null)
                {
                    Log.Information("[ModMenu] level members: ComponentLevel -> " + Rf.ListMembers(targets[0], "level")
                        + " | PlayerStats -> " + Rf.ListMembers(targets[1], "level"));
                }
            }
            target = m_levelTarget;
            member = m_levelMember;
            return m_levelTarget != null;
        }

        public string LevelDiagnostics()
        {
            object a = Rf.Get(Player, "PlayerData");
            object b = Rf.FindComponent(Player, "ComponentLevel");
            return "PlayerData: " + Rf.ListMembers(a, "level") + "  |  ComponentLevel: " + Rf.ListMembers(b, "level");
        }

        readonly Dictionary<string, Component> m_found = new Dictionary<string, Component>();

        public Component Find(string typeName)
        {
            if (!m_found.TryGetValue(typeName, out Component component))
            {
                component = Rf.FindComponent(Player, typeName);
                m_found[typeName] = component;
            }
            return component;
        }

        void Cache()
        {
            if (m_cached) return;
            m_cached = true;
            m_health = Rf.FindComponent(Player, "ComponentHealth");
            m_vitals = Rf.FindComponent(Player, "ComponentVitalStats");
            m_locomotion = Rf.FindComponent(Player, "ComponentLocomotion");
        }

        void ApplyCheats()
        {
            Cache();

            if (LockHealth)
                Rf.Set(m_health, "Health", 1f);

            if (LockFood)
            {
                Rf.Set(m_vitals, "Food", 1f);
                Rf.Set(m_vitals, "Stamina", 1f);
            }

            if (Fly || m_flyWasOn)
            {
                Rf.Set(m_locomotion, "IsCreativeFlyEnabled", Fly);
                m_flyWasOn = Fly;
            }

            for (int i = Frozen.Count - 1; i >= 0; i--)
            {
                VarFrozen frozen = Frozen[i];
                try
                {
                    frozen.Member.Set(frozen.Owner, frozen.Value);
                    frozen.Errors = 0;
                }
                catch (Exception)
                {
                    if (++frozen.Errors > 30) Frozen.RemoveAt(i);
                }
            }

            if (LevelLock.HasValue && TryGetLevelMember(out object target, out string member))
                Rf.Set(target, member, LevelLock.Value);
        }

        public override void Update()
        {
            if (m_button.IsClicked)
                DialogsManager.ShowDialog(Player.GuiWidget, new ModMenuDialog(this));

            ApplyCheats();
        }
    }

    // ------------------------------------------------------------------
    // The menu window. Four separate tabs: Items, Level, Immortal, Fly.
    // ------------------------------------------------------------------
    public class ModMenuDialog : Dialog
    {
        class Entry
        {
            public int Value;
            public string Name;
            public string Lower;
        }

        const int PageSize = 5;
        const int TabCount = 7;
        static readonly string[] TabNames = { "Items", "Level", "God", "Fly", "Stats", "Warp", "Vars" };

        static Dictionary<string, List<Entry>> s_byCategory;
        static List<string> s_categories;

        readonly ModMenuLauncher m_launcher;
        // stats tab
        class StatDef
        {
            public string Label;
            public string Component;
            public string Member;
            public double Step;
            public double Min;
            public double Max;
            public double Reset;
        }

        static readonly StatDef[] Stats =
        {
            new StatDef { Label = "Health", Component = "ComponentHealth", Member = "Health", Step = 0.1, Min = 0, Max = 1, Reset = 1 },
            new StatDef { Label = "Breath", Component = "ComponentHealth", Member = "Air", Step = 0.1, Min = 0, Max = 1, Reset = 1 },
            new StatDef { Label = "Food", Component = "ComponentVitalStats", Member = "Food", Step = 0.1, Min = 0, Max = 1, Reset = 1 },
            new StatDef { Label = "Stamina", Component = "ComponentVitalStats", Member = "Stamina", Step = 0.1, Min = 0, Max = 1, Reset = 1 },
            new StatDef { Label = "Sleep", Component = "ComponentVitalStats", Member = "Sleep", Step = 0.1, Min = 0, Max = 1, Reset = 1 },
            new StatDef { Label = "Temperature", Component = "ComponentVitalStats", Member = "Temperature", Step = 1, Min = 0, Max = 24, Reset = 12 },
            new StatDef { Label = "Wetness", Component = "ComponentVitalStats", Member = "Wetness", Step = 0.1, Min = 0, Max = 1, Reset = 0 },
            new StatDef { Label = "Attack power", Component = "ComponentMiner", Member = "AttackPower", Step = 1, Min = 0, Max = 1000, Reset = 1 }
        };

        BevelledButtonWidget[] m_statValue;
        BevelledButtonWidget[] m_statMinus;
        BevelledButtonWidget[] m_statPlus;
        BevelledButtonWidget[] m_statReset;
        int m_statTick;

        // warp tab
        LabelWidget m_warpPosition;
        LabelWidget m_warpSaved;
        BevelledButtonWidget[] m_warpShift;
        BevelledButtonWidget m_warpType;
        BevelledButtonWidget m_warpSpawn;
        BevelledButtonWidget m_warpSave;
        BevelledButtonWidget m_warpGoSaved;

        static readonly string[] WarpLabels = { "X -50", "X +50", "Z -50", "Z +50", "Up +10", "Up +50", "Down -10", "Down -50" };
        static readonly float[][] WarpDeltas =
        {
            new[] { -50f, 0f, 0f }, new[] { 50f, 0f, 0f }, new[] { 0f, 0f, -50f }, new[] { 0f, 0f, 50f },
            new[] { 0f, 10f, 0f }, new[] { 0f, 50f, 0f }, new[] { 0f, -10f, 0f }, new[] { 0f, -50f, 0f }
        };
        readonly ComponentPlayer m_player;
        ModMenuEditor m_editor;

        // common
        readonly BevelledButtonWidget m_closeButton;
        readonly BevelledButtonWidget[] m_tabButtons = new BevelledButtonWidget[TabCount];
        readonly StackPanelWidget[] m_panels 
