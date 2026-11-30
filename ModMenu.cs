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
        readonly StackPanelWidget[] m_panels = new StackPanelWidget[TabCount];
        readonly LabelWidget m_statusLabel;
        int m_tab;

        // items tab
        readonly List<Entry> m_filtered = new List<Entry>();
        readonly StackPanelWidget[] m_rows = new StackPanelWidget[PageSize];
        readonly BlockIconWidget[] m_icons = new BlockIconWidget[PageSize];
        readonly BevelledButtonWidget[] m_rowButtons = new BevelledButtonWidget[PageSize];
        readonly BevelledButtonWidget[] m_amountButtons;
        readonly int[] m_amounts = { 1, 10, 40 };
        readonly LabelWidget m_categoryLabel;
        readonly LabelWidget m_pageLabel;
        readonly BevelledButtonWidget m_prevCategory;
        readonly BevelledButtonWidget m_nextCategory;
        readonly BevelledButtonWidget m_searchButton;
        readonly BevelledButtonWidget m_prevPage;
        readonly BevelledButtonWidget m_nextPage;
        readonly BevelledButtonWidget m_giveButton;
        int m_amountIndex = 1;
        int m_categoryIndex;
        int m_page;
        string m_filter = "";
        Entry m_selected;

        // level tab
        readonly LabelWidget m_levelInfo;
        readonly LabelWidget m_levelLock;
        readonly LabelWidget m_levelDiag;
        readonly BevelledButtonWidget[] m_levelButtons = new BevelledButtonWidget[4];
        readonly int[] m_levelDeltas = { -10, -1, 1, 10 };
        readonly BevelledButtonWidget m_levelType;
        readonly BevelledButtonWidget m_levelRelease;

        // immortal tab
        readonly BevelledButtonWidget m_healthButton;
        readonly BevelledButtonWidget m_foodButton;

        // fly tab
        readonly BevelledButtonWidget m_flyButton;

        static Widget Spacer()
        {
            return new CanvasWidget { Size = new Vector2(float.PositiveInfinity, 0f) };
        }

        static Widget Centered(LabelWidget label, float width, float height)
        {
            label.HorizontalAlignment = WidgetAlignment.Center;
            label.VerticalAlignment = WidgetAlignment.Center;
            CanvasWidget box = new CanvasWidget { Size = new Vector2(width, height) };
            box.AddChildren(label);
            return box;
        }

        public ModMenuDialog(ModMenuLauncher launcher)
        {
            m_launcher = launcher;
            m_player = launcher.Player;
            EnsureEntries(m_player);

            Color accent = new Color(86, 156, 255);
            Color panelFill = new Color(14, 18, 30, 242);
            Color dim = new Color(160, 170, 190);

            CanvasWidget window = new CanvasWidget
            {
                Size = new Vector2(660f, 480f),
                HorizontalAlignment = WidgetAlignment.Center,
                VerticalAlignment = WidgetAlignment.Center
            };
            window.AddChildren(new RectangleWidget { FillColor = panelFill, OutlineColor = accent });

            StackPanelWidget content = new StackPanelWidget
            {
                Direction = LayoutDirection.Vertical,
                Margin = new Vector2(14f, 10f)
            };

            // ---- header ----
            StackPanelWidget header = new StackPanelWidget { Direction = LayoutDirection.Horizontal };
            header.AddChildren(new LabelWidget { Text = "MOD MENU", Color = accent, VerticalAlignment = WidgetAlignment.Center });
            header.AddChildren(Spacer());
            m_closeButton = new BevelledButtonWidget { Text = "Close", Size = new Vector2(100f, 38f), Margin = new Vector2(3f, 0f) };
            header.AddChildren(m_closeButton);
            content.AddChildren(header);

            // ---- tab buttons ----
            StackPanelWidget tabs = new StackPanelWidget { Direction = LayoutDirection.Horizontal };
            for (int i = 0; i < TabCount; i++)
            {
                m_tabButtons[i] = new BevelledButtonWidget { Size = new Vector2(84f, 38f), Margin = new Vector2(2f, 2f) };
                tabs.AddChildren(m_tabButtons[i]);
            }
            content.AddChildren(tabs);

            // ---- tab 0: items ----
            StackPanelWidget items = new StackPanelWidget { Direction = LayoutDirection.Vertical };

            StackPanelWidget categoryRow = new StackPanelWidget { Direction = LayoutDirection.Horizontal };
            m_prevCategory = new BevelledButtonWidget { Text = "<", Size = new Vector2(60f, 38f), Margin = new Vector2(3f, 0f) };
            m_nextCategory = new BevelledButtonWidget { Text = ">", Size = new Vector2(60f, 38f), Margin = new Vector2(3f, 0f) };
            m_categoryLabel = new LabelWidget { Color = Color.White };
            m_searchButton = new BevelledButtonWidget { Text = "Search", Size = new Vector2(110f, 38f), Margin = new Vector2(3f, 0f) };
            categoryRow.AddChildren(m_prevCategory);
            categoryRow.AddChildren(Centered(m_categoryLabel, 260f, 38f));
            categoryRow.AddChildren(m_nextCategory);
            categoryRow.AddChildren(Spacer());
            categoryRow.AddChildren(m_searchButton);
            items.AddChildren(categoryRow);

            for (int i = 0; i < PageSize; i++)
            {
                m_icons[i] = new BlockIconWidget
                {
                    Size = new Vector2(34f, 34f),
                    VerticalAlignment = WidgetAlignment.Center,
                    Margin = new Vector2(4f, 0f)
                };
                m_rowButtons[i] = new BevelledButtonWidget { Size = new Vector2(560f, 38f), Margin = new Vector2(2f, 1f) };
                m_rows[i] = new StackPanelWidget { Direction = LayoutDirection.Horizontal };
                m_rows[i].AddChildren(m_icons[i]);
                m_rows[i].AddChildren(m_rowButtons[i]);
                items.AddChildren(m_rows[i]);
            }

            StackPanelWidget bottomRow = new StackPanelWidget { Direction = LayoutDirection.Horizontal };
            m_prevPage = new BevelledButtonWidget { Text = "<", Size = new Vector2(56f, 38f), Margin = new Vector2(3f, 0f) };
            m_nextPage = new BevelledButtonWidget { Text = ">", Size = new Vector2(56f, 38f), Margin = new Vector2(3f, 0f) };
            m_pageLabel = new LabelWidget { Color = dim };
            bottomRow.AddChildren(m_prevPage);
            bottomRow.AddChildren(m_nextPage);
            bottomRow.AddChildren(Centered(m_pageLabel, 110f, 38f));
            bottomRow.AddChildren(Spacer());
            m_amountButtons = new BevelledButtonWidget[m_amounts.Length];
            for (int i = 0; i < m_amounts.Length; i++)
            {
                m_amountButtons[i] = new BevelledButtonWidget { Size = new Vector2(70f, 38f), Margin = new Vector2(3f, 0f) };
                bottomRow.AddChildren(m_amountButtons[i]);
            }
            m_giveButton = new BevelledButtonWidget { Text = "GIVE", Size = new Vector2(96f, 38f), Margin = new Vector2(6f, 0f) };
            bottomRow.AddChildren(m_giveButton);
            items.AddChildren(bottomRow);
            m_panels[0] = items;

            // ---- tab 1: level ----
            StackPanelWidget level = new StackPanelWidget { Direction = LayoutDirection.Vertical };
            m_levelInfo = new LabelWidget { Color = Color.White, Margin = new Vector2(4f, 6f) };
            m_levelLock = new LabelWidget { Color = dim, Margin = new Vector2(4f, 2f) };
            level.AddChildren(m_levelInfo);
            level.AddChildren(m_levelLock);

            StackPanelWidget levelRow = new StackPanelWidget { Direction = LayoutDirection.Horizontal };
            for (int i = 0; i < m_levelButtons.Length; i++)
            {
                string text = m_levelDeltas[i] > 0 ? "+" + m_levelDeltas[i] : m_levelDeltas[i].ToString();
                m_levelButtons[i] = new BevelledButtonWidget { Text = text, Size = new Vector2(100f, 42f), Margin = new Vector2(3f, 6f) };
                levelRow.AddChildren(m_levelButtons[i]);
            }
            level.AddChildren(levelRow);

            StackPanelWidget levelRow2 = new StackPanelWidget { Direction = LayoutDirection.Horizontal };
            m_levelType = new BevelledButtonWidget { Text = "Type number", Size = new Vector2(200f, 42f), Margin = new Vector2(3f, 6f) };
            m_levelRelease = new BevelledButtonWidget { Text = "Release", Size = new Vector2(160f, 42f), Margin = new Vector2(3f, 6f) };
            levelRow2.AddChildren(m_levelType);
            levelRow2.AddChildren(m_levelRelease);
            level.AddChildren(levelRow2);

            m_levelDiag = new LabelWidget { Color = dim, FontScale = 0.6f, Margin = new Vector2(4f, 6f) };
            level.AddChildren(m_levelDiag);
            m_panels[1] = level;

            // ---- tab 2: immortal ----
            StackPanelWidget immortal = new StackPanelWidget { Direction = LayoutDirection.Vertical };
            immortal.AddChildren(new LabelWidget { Text = "Keeps the value full every frame.", Color = dim, Margin = new Vector2(4f, 8f) });
            m_healthButton = new BevelledButtonWidget { Size = new Vector2(320f, 46f), Margin = new Vector2(3f, 6f) };
            m_foodButton = new BevelledButtonWidget { Size = new Vector2(320f, 46f), Margin = new Vector2(3f, 6f) };
            immortal.AddChildren(m_healthButton);
            immortal.AddChildren(m_foodButton);
            immortal.AddChildren(new LabelWidget { Text = "Very large damage in one hit may still kill.", Color = dim, FontScale = 0.7f, Margin = new Vector2(4f, 8f) });
            m_panels[2] = immortal;

            // ---- tab 3: fly ----
            StackPanelWidget fly = new StackPanelWidget { Direction = LayoutDirection.Vertical };
            fly.AddChildren(new LabelWidget { Text = "Fly in survival mode.", Color = dim, Margin = new Vector2(4f, 8f) });
            m_flyButton = new BevelledButtonWidget { Size = new Vector2(320f, 46f), Margin = new Vector2(3f, 6f) };
            fly.AddChildren(m_flyButton);
            fly.AddChildren(new LabelWidget { Text = "Jump to go up. If nothing happens, tell the developer.", Color = dim, FontScale = 0.7f, Margin = new Vector2(4f, 8f) });
            m_panels[3] = fly;

            // ---- tab 4: stats, tab 5: warp ----
            m_panels[4] = BuildStatsPanel(dim);
            m_panels[5] = BuildWarpPanel(dim);

            // ---- tab 6: variable editor (the original browser: many rows, drill down, search) ----
            m_editor = new ModMenuEditor(launcher);
            m_panels[6] = m_editor.Root;

            for (int i = 0; i < TabCount; i++)
                content.AddChildren(m_panels[i]);

            // ---- status ----
            m_statusLabel = new LabelWidget { Color = dim, FontScale = 0.7f, Margin = new Vector2(2f, 4f) };
            content.AddChildren(m_statusLabel);

            window.AddChildren(content);

            HashSet<object> keepGameFont = new HashSet<object>();
            foreach (BevelledButtonWidget rowButton in m_rowButtons) keepGameFont.Add(rowButton);
            UiFont.ApplyTree(window, keepGameFont);
            AddChildren(window);

            RefreshAmountButtons();
            SelectCategory(0);
            RefreshToggles();
            RefreshLevel();
            ShowTab(0);
        }

        // ------------------------------------------------------------ data
        static void EnsureEntries(ComponentPlayer player)
        {
            if (s_byCategory != null) return;

            SubsystemTerrain terrain = player.Project.FindSubsystem<SubsystemTerrain>(true);
            Dictionary<string, List<Entry>> byCategory = new Dictionary<string, List<Entry>>();
            HashSet<int> seen = new HashSet<int>();

            foreach (Block block in BlocksManager.Blocks)
            {
                if (block == null) continue;
                IEnumerable<int> values = block.GetCreativeValues();
                if (values == null) continue;

                foreach (int value in values)
                {
                    if (!seen.Add(value)) continue;
                    string name = block.GetDisplayName(terrain, value);
                    if (string.IsNullOrEmpty(name)) continue;

                    string category = block.GetCategory(value);
                    if (string.IsNullOrEmpty(category)) category = "Other";

                    if (!byCategory.TryGetValue(category, out List<Entry> list))
                    {
                        list = new List<Entry>();
                        byCategory[category] = list;
                    }
                    list.Add(new Entry { Value = value, Name = name, Lower = name.ToLowerInvariant() });
                }
            }

            foreach (List<Entry> list in byCategory.Values)
                list.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));

            List<string> categories = new List<string>(byCategory.Keys);
            categories.Sort(StringComparer.OrdinalIgnoreCase);

            s_byCategory = byCategory;
            s_categories = categories;
        }

        // ------------------------------------------------------------ tabs
        void ShowTab(int tab)
        {
            m_tab = tab;
            for (int i = 0; i < TabCount; i++)
            {
                m_panels[i].IsVisible = i == tab;
                m_tabButtons[i].Text = i == tab ? "[" + TabNames[i] + "]" : TabNames[i];
            }
            if (tab == 0) RefreshPage();
            else if (tab == 1) RefreshLevel();
            else if (tab == 4) { m_statusLabel.Text = ""; RefreshStats(); }
            else if (tab == 5) { m_statusLabel.Text = ""; RefreshWarp(); }
            else if (tab == 6) { m_statusLabel.Text = ""; m_editor.Refresh(); }
            else m_statusLabel.Text = "";
        }

        // ------------------------------------------------------------ items
        void SelectCategory(int index)
        {
            int count = s_categories.Count;
            m_categoryIndex = ((index % count) + count) % count;
            m_categoryLabel.Text = s_categories[m_categoryIndex];
            UiFont.Fit(m_categoryLabel, m_categoryLabel.Text);
            ApplyFilter();
        }

        void ApplyFilter()
        {
            m_filtered.Clear();
            foreach (Entry entry in s_byCategory[s_categories[m_categoryIndex]])
            {
                if (m_filter.Length == 0 || entry.Lower.Contains(m_filter))
                    m_filtered.Add(entry);
            }
            m_page = 0;
            if (m_tab == 0) RefreshPage();
        }

        int PageCount()
        {
            return Math.Max(1, (m_filtered.Count + PageSize - 1) / PageSize);
        }

        void RefreshPage()
        {
            for (int i = 0; i < PageSize; i++)
            {
                int index = m_page * PageSize + i;
                if (index < m_filtered.Count)
                {
                    Entry entry = m_filtered[index];
                    m_rows[i].IsVisible = true;
                    m_icons[i].Value = entry.Value;
                    m_rowButtons[i].Text = (entry == m_selected ? "> " : "") + entry.Name;
                }
                else
                {
                    m_rows[i].IsVisible = false;
                }
            }
            m_pageLabel.Text = "Page " + (m_page + 1) + "/" + PageCount();
            string filterText = m_filter.Length == 0 ? "" : "  |  filter: " + m_filter;
            string selectedText = m_selected == null ? "" : "  |  selected: " + m_selected.Name;
            m_statusLabel.Text = m_filtered.Count + " items" + filterText + selectedText;
            UiFont.Fit(m_statusLabel, m_statusLabel.Text);
        }

        void RefreshAmountButtons()
        {
            for (int i = 0; i < m_amountButtons.Length; i++)
            {
                string text = "x" + m_amounts[i];
                m_amountButtons[i].Text = i == m_amountIndex ? "[" + text + "]" : text;
            }
        }

        void Give()
        {
            if (m_selected == null)
            {
                m_player.ComponentGui.DisplaySmallMessage("Pick an item first", Color.White, false, false);
                return;
            }

            int amount = m_amounts[m_amountIndex];
            IInventory inventory = m_player.ComponentMiner.Inventory;
            ComponentInventoryBase.AcquireItems(inventory, m_selected.Value, amount);
            m_player.ComponentGui.DisplaySmallMessage("+" + amount + "  " + m_selected.Name, Color.White, false, false);
        }

        // ------------------------------------------------------------ level
        void RefreshLevel()
        {
            if (m_launcher.TryGetLevelMember(out object target, out string member))
            {
                object current = Rf.Get(target, member);
                m_levelInfo.Text = "Current level: " + (current ?? "?");
                m_levelDiag.Text = "using " + target.GetType().Name + "." + member;
            }
            else
            {
                m_levelInfo.Text = "Level setting not found in this game version";
                m_levelDiag.Text = m_launcher.LevelDiagnostics();
            }
            m_levelLock.Text = m_launcher.LevelLock.HasValue
                ? "Locked at level " + m_launcher.LevelLock.Value
                : "Not locked (the game controls the level)";
        }

        void ChangeLevel(double delta)
        {
            double baseValue = 1;
            if (m_launcher.LevelLock.HasValue)
            {
                baseValue = m_launcher.LevelLock.Value;
            }
            else if (m_launcher.TryGetLevelMember(out object target, out string member))
            {
                object current = Rf.Get(target, member);
                if (current != null)
                {
                    try { baseValue = System.Convert.ToDouble(current); } catch (Exception) { }
                }
            }
            SetLevel(baseValue + delta);
        }

        void SetLevel(double value)
        {
            if (value < 1) value = 1;
            if (value > 9999) value = 9999;
            m_launcher.LevelLock = Math.Round(value);
            RefreshLevel();
        }

        // ------------------------------------------------------------ toggles
        void RefreshToggles()
        {
            m_healthButton.Text = "Health never drops: " + (m_launcher.LockHealth ? "ON" : "OFF");
            m_foodButton.Text = "Never hungry: " + (m_launcher.LockFood ? "ON" : "OFF");
            m_flyButton.Text = "Fly: " + (m_launcher.Fly ? "ON" : "OFF");
        }

        // ------------------------------------------------------------ stats / warp
        void Msg(string text)
        {
            m_player.ComponentGui.DisplaySmallMessage(text, Color.White, false, false);
        }

        static string FormatNumber(double? value)
        {
            return value.HasValue ? value.Value.ToString("0.##", CultureInfo.InvariantCulture) : "n/a";
        }

        StackPanelWidget BuildStatsPanel(Color dim)
        {
            StackPanelWidget panel = new StackPanelWidget { Direction = LayoutDirection.Vertical };
            int count = Stats.Length;
            m_statValue = new BevelledButtonWidget[count];
            m_statMinus = new BevelledButtonWidget[count];
            m_statPlus = new BevelledButtonWidget[count];
            m_statReset = new BevelledButtonWidget[count];

            for (int i = 0; i < count; i++)
            {
                StackPanelWidget row = new StackPanelWidget { Direction = LayoutDirection.Horizontal };
                row.AddChildren(Centered(new LabelWidget { Text = Stats[i].Label, Color = Color.White }, 170f, 36f));
                m_statMinus[i] = new BevelledButtonWidget { Text = "-", Size = new Vector2(56f, 34f), Margin = new Vector2(3f, 1f) };
                m_statValue[i] = new BevelledButtonWidget { Size = new Vector2(130f, 34f), Margin = new Vector2(3f, 1f) };
                m_statPlus[i] = new BevelledButtonWidget { Text = "+", Size = new Vector2(56f, 34f), Margin = new Vector2(3f, 1f) };
                m_statReset[i] = new BevelledButtonWidget { Text = "Reset", Size = new Vector2(90f, 34f), Margin = new Vector2(3f, 1f) };
                row.AddChildren(m_statMinus[i]);
                row.AddChildren(m_statValue[i]);
                row.AddChildren(m_statPlus[i]);
                row.AddChildren(m_statReset[i]);
                panel.AddChildren(row);
            }

            panel.AddChildren(new LabelWidget { Text = "Tap a number to type a value. Health, food etc. are 0 to 1.", Color = dim, FontScale = 0.7f, Margin = new Vector2(4f, 4f) });
            return panel;
        }

        double? ReadStat(StatDef def)
        {
            object value = Rf.Get(m_launcher.Find(def.Component), def.Member);
            if (value == null) return null;
            try { return System.Convert.ToDouble(value); }
            catch (Exception) { return null; }
        }

        void WriteStat(StatDef def, double value)
        {
            value = Math.Round(Math.Max(def.Min, Math.Min(def.Max, value)), 3);
            if (!Rf.Set(m_launcher.Find(def.Component), def.Member, (float)value))
                Msg("Not available: " + def.Label);
        }

        void ChangeStat(StatDef def, double delta)
        {
            double? current = ReadStat(def);
            if (!current.HasValue)
            {
                Msg("Not available: " + def.Label);
                return;
            }
            WriteStat(def, current.Value + delta);
            RefreshStats();
        }

        void RefreshStats()
        {
            for (int i = 0; i < Stats.Length; i++)
                m_statValue[i].Text = FormatNumber(ReadStat(Stats[i]));
        }

        void UpdateStats()
        {
            for (int i = 0; i < Stats.Length; i++)
            {
                StatDef def = Stats[i];
                if (m_statMinus[i].IsClicked) ChangeStat(def, -def.Step);
                if (m_statPlus[i].IsClicked) ChangeStat(def, def.Step);
                if (m_statReset[i].IsClicked)
                {
                    WriteStat(def, def.Reset);
                    RefreshStats();
                }
                if (m_statValue[i].IsClicked)
                {
                    DialogsManager.ShowDialog(m_player.GuiWidget, new TextBoxDialog("Set " + def.Label, FormatNumber(ReadStat(def)), 10, text =>
                    {
                        if (double.TryParse((text ?? "").Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double typed))
                        {
                            WriteStat(def, typed);
                            RefreshStats();
                        }
                    }));
                }
            }

            if (++m_statTick % 15 == 0) RefreshStats();
        }

        StackPanelWidget BuildWarpPanel(Color dim)
        {
            StackPanelWidget panel = new StackPanelWidget { Direction = LayoutDirection.Vertical };
            m_warpPosition = new LabelWidget { Color = Color.White, Margin = new Vector2(4f, 6f) };
            m_warpSaved = new LabelWidget { Color = dim, FontScale = 0.8f, Margin = new Vector2(4f, 2f) };
            panel.AddChildren(m_warpPosition);
            panel.AddChildren(m_warpSaved);

            m_warpShift = new BevelledButtonWidget[WarpLabels.Length];
            for (int rowStart = 0; rowStart < WarpLabels.Length; rowStart += 4)
            {
                StackPanelWidget row = new StackPanelWidget { Direction = LayoutDirection.Horizontal };
                for (int i = rowStart; i < rowStart + 4; i++)
                {
                    m_warpShift[i] = new BevelledButtonWidget { Text = WarpLabels[i], Size = new Vector2(120f, 42f), Margin = new Vector2(3f, 4f) };
                    row.AddChildren(m_warpShift[i]);
                }
                panel.AddChildren(row);
            }

            StackPanelWidget row3 = new StackPanelWidget { Direction = LayoutDirection.Horizontal };
            m_warpType = new BevelledButtonWidget { Text = "Type x,y,z", Size = new Vector2(190f, 42f), Margin = new Vector2(3f, 4f) };
            m_warpSpawn = new BevelledButtonWidget { Text = "Go to spawn", Size = new Vector2(190f, 42f), Margin = new Vector2(3f, 4f) };
            row3.AddChildren(m_warpType);
            row3.AddChildren(m_warpSpawn);
            panel.AddChildren(row3);

            StackPanelWidget row4 = new StackPanelWidget { Direction = LayoutDirection.Horizontal };
            m_warpSave = new BevelledButtonWidget { Text = "Save this spot", Size = new Vector2(190f, 42f), Margin = new Vector2(3f, 4f) };
            m_warpGoSaved = new BevelledButtonWidget { Text = "Go to saved spot", Size = new Vector2(190f, 42f), Margin = new Vector2(3f, 4f) };
            row4.AddChildren(m_warpSave);
            row4.AddChildren(m_warpGoSaved);
            panel.AddChildren(row4);

            return panel;
        }

        bool TryGetPosition(out Vector3 position)
        {
            object value = Rf.Get(m_launcher.Find("ComponentBody"), "Position");
            if (value is Vector3 found)
            {
                position = found;
                return true;
            }
            position = new Vector3(0f, 0f, 0f);
            return false;
        }

        void Teleport(Vector3 position)
        {
            Component body = m_launcher.Find("ComponentBody");
            if (!Rf.Set(body, "Position", position))
            {
                Msg("Cannot move the player");
                return;
            }
            Rf.Set(body, "Velocity", new Vector3(0f, 0f, 0f));
            RefreshWarp();
        }

        static string FormatVector(Vector3 v)
        {
            return v.X.ToString("0.#", CultureInfo.InvariantCulture) + ", "
                + v.Y.ToString("0.#", CultureInfo.InvariantCulture) + ", "
                + v.Z.ToString("0.#", CultureInfo.InvariantCulture);
        }

        void RefreshWarp()
        {
            m_warpPosition.Text = TryGetPosition(out Vector3 position) ? "Position: " + FormatVector(position) : "Position: not available";
            m_warpSaved.Text = m_launcher.SavedSpot.HasValue ? "Saved spot: " + FormatVector(m_launcher.SavedSpot.Value) : "No saved spot yet";
        }

        void UpdateWarp()
        {
            for (int i = 0; i < m_warpShift.Length; i++)
            {
                if (m_warpShift[i].IsClicked && TryGetPosition(out Vector3 current))
                {
                    float[] d = WarpDeltas[i];
                    Teleport(new Vector3(current.X + d[0], current.Y + d[1], current.Z + d[2]));
                }
            }

            if (m_warpSave.IsClicked && TryGetPosition(out Vector3 here))
            {
                m_launcher.SavedSpot = here;
                Msg("Spot saved");
                RefreshWarp();
            }

            if (m_warpGoSaved.IsClicked)
            {
                if (m_launcher.SavedSpot.HasValue) Teleport(m_launcher.SavedSpot.Value);
                else Msg("Nothing saved yet");
            }

            if (m_warpSpawn.IsClicked)
            {
                object spawn = Rf.Get(Rf.Get(m_player, "PlayerData"), "SpawnPosition");
                if (spawn is Vector3 spawnPosition) Teleport(new Vector3(spawnPosition.X, spawnPosition.Y + 1f, spawnPosition.Z));
                else Msg("Spawn position not found");
            }

            if (m_warpType.IsClicked)
            {
                string initial = TryGetPosition(out Vector3 now) ? FormatVector(now).Replace(" ", "") : "";
                DialogsManager.ShowDialog(m_player.GuiWidget, new TextBoxDialog("Go to x,y,z", initial, 40, text =>
                {
                    string[] parts = (text ?? "").Split(',');
                    if (parts.Length == 3
                        && float.TryParse(parts[0].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out float x)
                        && float.TryParse(parts[1].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out float y)
                        && float.TryParse(parts[2].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out float z))
                    {
                        Teleport(new Vector3(x, y, z));
                    }
                    else
                    {
                        Msg("Use the form x,y,z");
                    }
                }));
            }
        }

        // ------------------------------------------------------------ update
        public override void Update()
        {
            if (m_closeButton.IsClicked || Input.Cancel)
            {
                DialogsManager.HideDialog(this);
                return;
            }

            for (int i = 0; i < TabCount; i++)
            {
                if (m_tabButtons[i].IsClicked) ShowTab(i);
            }

            if (m_tab == 0) UpdateItems();
            else if (m_tab == 1) UpdateLevel();
            else if (m_tab == 4) UpdateStats();
            else if (m_tab == 5) UpdateWarp();
            else if (m_tab == 6) m_editor.Update();
            else UpdateToggles();
        }

        void UpdateItems()
        {
            if (m_prevCategory.IsClicked) SelectCategory(m_categoryIndex - 1);
            if (m_nextCategory.IsClicked) SelectCategory(m_categoryIndex + 1);

            if (m_searchButton.IsClicked)
            {
                DialogsManager.ShowDialog(m_player.GuiWidget, new TextBoxDialog("Search in " + s_categories[m_categoryIndex], m_filter, 30, text =>
                {
                    m_filter = (text ?? "").Trim().ToLowerInvariant();
                    ApplyFilter();
                }));
            }

            if (m_prevPage.IsClicked && m_page > 0)
            {
                m_page--;
                RefreshPage();
            }
            if (m_nextPage.IsClicked && m_page < PageCount() - 1)
            {
                m_page++;
                RefreshPage();
            }

            for (int i = 0; i < PageSize; i++)
            {
                if (m_rowButtons[i].IsClicked)
                {
                    int index = m_page * PageSize + i;
                    if (index < m_filtered.Count)
                    {
                        m_selected = m_filtered[index];
                        RefreshPage();
                    }
                }
            }

            for (int i = 0; i < m_amountButtons.Length; i++)
            {
                if (m_amountButtons[i].IsClicked)
                {
                    m_amountIndex = i;
                    RefreshAmountButtons();
                }
            }

            if (m_giveButton.IsClicked) Give();
        }

        void UpdateLevel()
        {
            for (int i = 0; i < m_levelButtons.Length; i++)
            {
                if (m_levelButtons[i].IsClicked) ChangeLevel(m_levelDeltas[i]);
            }

            if (m_levelType.IsClicked)
            {
                DialogsManager.ShowDialog(m_player.GuiWidget, new TextBoxDialog("Set level (1-9999)", "", 4, text =>
                {
                    if (double.TryParse((text ?? "").Trim(), out double value)) SetLevel(value);
                }));
            }

            if (m_levelRelease.IsClicked)
            {
                m_launcher.LevelLock = null;
                RefreshLevel();
            }
        }

        void UpdateToggles()
        {
            if (m_tab == 2)
            {
                if (m_healthButton.IsClicked)
                {
                    m_launcher.LockHealth = !m_launcher.LockHealth;
                    RefreshToggles();
                }
                if (m_foodButton.IsClicked)
                {
                    m_launcher.LockFood = !m_launcher.LockFood;
                    RefreshToggles();
                }
            }
            else if (m_tab == 3)
            {
                if (m_flyButton.IsClicked)
                {
                    m_launcher.Fly = !m_launcher.Fly;
                    RefreshToggles();
                }
            }
        }
    }

    // ------------------------------------------------------------------
    // Variable editor: a reflection-based browser for the game's objects.
    // ------------------------------------------------------------------
    public class VarMember
    {
        public string Name;
        public Type Type;
        public Func<object, object> Get;
        public Action<object, object> Set;

        const BindingFlags Flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
        const int MaxElements = 300;

        public static List<VarMember> Build(object target)
        {
            List<VarMember> list = new List<VarMember>();
            if (target == null || target is string) return list;

            IEnumerable enumerable = target as IEnumerable;
            if (enumerable != null)
            {
                IList ilist = target as IList;
                List<object> snapshot = new List<object>();
                try
                {
                    foreach (object element in enumerable)
                    {
                        snapshot.Add(element);
                        if (snapshot.Count >= MaxElements) break;
                    }
                }
                catch (Exception) { }

                for (int i = 0; i < snapshot.Count; i++)
                {
                    int index = i;
                    object item = snapshot[i];
                    VarMember member = new VarMember();
                    member.Name = "[" + index + "]" + (item == null ? "" : "  " + item.GetType().Name);
                    member.Type = item == null ? typeof(object) : item.GetType();
                    if (ilist != null)
                    {
                        member.Get = o => ilist[index];
                        member.Set = (o, v) => ilist[index] = v;
                    }
                    else
                    {
                        member.Get = o => snapshot[index];
                    }
                    list.Add(member);
                }
                return list;
            }

            HashSet<string> seen = new HashSet<string>();
            for (Type type = target.GetType(); type != null && type != typeof(object) && type != typeof(ValueType); type = type.BaseType)
            {
                foreach (FieldInfo field in type.GetFields(Flags))
                {
                    if (field.IsStatic || field.Name.IndexOf('<') >= 0) continue;
                    if (!seen.Add("F:" + field.Name)) continue;
                    FieldInfo f = field;
                    VarMember member = new VarMember();
                    member.Name = f.Name;
                    member.Type = f.FieldType;
                    member.Get = o => f.GetValue(o);
                    member.Set = (o, v) => f.SetValue(o, v);
                    list.Add(member);
                }
                foreach (PropertyInfo property in type.GetProperties(Flags))
                {
                    if (property.GetIndexParameters().Length != 0 || !property.CanRead) continue;
                    if (!seen.Add("P:" + property.Name)) continue;
                    PropertyInfo p = property;
                    VarMember member = new VarMember();
                    member.Name = p.Name;
                    member.Type = p.PropertyType;
                    member.Get = o => p.GetValue(o);
                    if (p.CanWrite) member.Set = (o, v) => p.SetValue(o, v);
                    list.Add(member);
                }
            }

            list.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
            return list;
        }
    }

    public class VarFrozen
    {
        public object Owner;
        public VarMember Member;
        public object Value;
        public string Label;
        public int Errors;
    }

    public class ModMenuEditor
    {
        const int PageSize = 5;
        static readonly object Failed = new object();

        enum View { Roots, Object, Frozen }

        class Node
        {
            public string Title;
            public object Target;
            public List<VarMember> Members;
            public Action<object> WriteBack;
        }

        class Row
        {
            public string Key;
            public Func<string> Text;
            public Func<string> Side;
            public Action OnMain;
            public Action OnSide;
        }

        public readonly StackPanelWidget Root;

        readonly ModMenuLauncher m_launcher;
        readonly ComponentPlayer m_player;
        readonly LabelWidget m_pathLabel;
        readonly LabelWidget m_pageLabel;
        readonly BevelledButtonWidget m_back;
        readonly BevelledButtonWidget m_home;
        readonly BevelledButtonWidget m_search;
        readonly BevelledButtonWidget m_frozenButton;
        readonly BevelledButtonWidget m_prev;
        readonly BevelledButtonWidget m_next;
        readonly StackPanelWidget[] m_rowPanels = new StackPanelWidget[PageSize];
        readonly BevelledButtonWidget[] m_main = new BevelledButtonWidget[PageSize];
        readonly BevelledButtonWidget[] m_side = new BevelledButtonWidget[PageSize];

        readonly List<Node> m_stack = new List<Node>();
        readonly List<Row> m_all = new List<Row>();
        readonly List<Row> m_shown = new List<Row>();
        View m_view = View.Roots;
        string m_filter = "";
        int m_page;
        int m_tick;

        static Widget Spacer()
        {
            return new CanvasWidget { Size = new Vector2(float.PositiveInfinity, 0f) };
        }

        public ModMenuEditor(ModMenuLauncher launcher)
        {
            m_launcher = launcher;
            m_player = launcher.Player;
            Color dim = new Color(160, 170, 190);

            Root = new StackPanelWidget { Direction = LayoutDirection.Vertical };

            StackPanelWidget nav = new StackPanelWidget { Direction = LayoutDirection.Horizontal };
            m_back = new BevelledButtonWidget { Text = "< Back", Size = new Vector2(110f, 38f), Margin = new Vector2(3f, 0f) };
            m_home = new BevelledButtonWidget { Text = "Home", Size = new Vector2(100f, 38f), Margin = new Vector2(3f, 0f) };
            m_search = new BevelledButtonWidget { Text = "Search", Size = new Vector2(110f, 38f), Margin = new Vector2(3f, 0f) };
            m_frozenButton = new BevelledButtonWidget { Size = new Vector2(150f, 38f), Margin = new Vector2(3f, 0f) };
            nav.AddChildren(m_back);
            nav.AddChildren(m_home);
            nav.AddChildren(m_search);
            nav.AddChildren(Spacer());
            nav.AddChildren(m_frozenButton);
            Root.AddChildren(nav);

            m_pathLabel = new LabelWidget { Color = dim, FontScale = 0.7f, Margin = new Vector2(4f, 4f) };
            Root.AddChildren(m_pathLabel);

            for (int i = 0; i < PageSize; i++)
            {
                m_main[i] = new BevelledButtonWidget { Size = new Vector2(450f, 38f), Margin = new Vector2(2f, 1f) };
                m_side[i] = new BevelledButtonWidget { Size = new Vector2(120f, 38f), Margin = new Vector2(2f, 1f) };
                m_rowPanels[i] = new StackPanelWidget { Direction = LayoutDirection.Horizontal };
                m_rowPanels[i].AddChildren(m_main[i]);
                m_rowPanels[i].AddChildren(m_side[i]);
                Root.AddChildren(m_rowPanels[i]);
            }

            StackPanelWidget bottom = new StackPanelWidget { Direction = LayoutDirection.Horizontal };
            m_prev = new BevelledButtonWidget { Text = "<", Size = new Vector2(56f, 38f), Margin = new Vector2(3f, 0f) };
            m_next = new BevelledButtonWidget { Text = ">", Size = new Vector2(56f, 38f), Margin = new Vector2(3f, 0f) };
            m_pageLabel = new LabelWidget { Color = dim, Margin = new Vector2(10f, 0f), VerticalAlignment = WidgetAlignment.Center };
            bottom.AddChildren(m_prev);
            bottom.AddChildren(m_next);
            bottom.AddChildren(m_pageLabel);
            Root.AddChildren(bottom);

            Home();
        }

        // ------------------------------------------------------------ helpers
        void Msg(string text)
        {
            m_player.ComponentGui.DisplaySmallMessage(text, Color.White, false, false);
        }

        static string Trunc(string text, int max)
        {
            if (text == null) return "";
            return text.Length <= max ? text : text.Substring(0, max - 2) + "..";
        }

        static string Short(Exception e)
        {
            Exception inner = e.InnerException ?? e;
            return Trunc(inner.Message, 60);
        }

        static string Fmt(object value)
        {
            if (value == Failed) return "<error>";
            if (value == null) return "null";
            Type type = value.GetType();
            if (value is string text) return "\"" + Trunc(text, 40) + "\"";
            if (type.IsPrimitive || type.IsEnum || value is decimal)
                return System.Convert.ToString(value, CultureInfo.InvariantCulture);
            if (value is IEnumerable)
            {
                ICollection collection = value as ICollection;
                return collection != null ? type.Name + " (" + collection.Count + ")" : type.Name;
            }
            if (type.IsValueType)
            {
                try { return Trunc(value.ToString(), 40); } catch (Exception) { return type.Name; }
            }
            return "{" + type.Name + "}";
        }

        static bool IsEditable(Type type)
        {
            return type == typeof(bool) || type == typeof(string) || type.IsEnum
                || type == typeof(byte) || type == typeof(sbyte) || type == typeof(short) || type == typeof(ushort)
                || type == typeof(int) || type == typeof(uint) || type == typeof(long) || type == typeof(ulong)
                || type == typeof(float) || type == typeof(double) || type == typeof(decimal);
        }

        static Type EffectiveType(VarMember member, object value)
        {
            Type type = member.Type;
            if (value != null && (type == typeof(object) || type.IsInterface || type.IsAbstract))
                type = value.GetType();
            return Nullable.GetUnderlyingType(type) ?? type;
        }

        static object SafeGet(Node node, VarMember member)
        {
            try { return member.Get(node.Target); }
            catch (Exception) { return Failed; }
        }

        static bool TryParse(Type type, string text, out object result)
        {
            result = null;
            if (type == typeof(string)) { result = text ?? ""; return true; }
            try
            {
                result = System.Convert.ChangeType((text ?? "").Trim(), type, CultureInfo.InvariantCulture);
                return true;
            }
            catch (Exception) { return false; }
        }

        string PathText()
        {
            List<string> titles = new List<string>();
            foreach (Node node in m_stack) titles.Add(node.Title);
            return string.Join(" > ", titles);
        }

        // ------------------------------------------------------------ navigation
        static Node MakeNode(string title, object target, Action<object> writeBack)
        {
            return new Node { Title = title, Target = target, WriteBack = writeBack, Members = VarMember.Build(target) };
        }

        void Home()
        {
            m_stack.Clear();
            m_view = View.Roots;
            m_filter = "";
            Rebuild();
        }

        void Push(Node node)
        {
            m_stack.Add(node);
            m_view = View.Object;
            m_filter = "";
            Rebuild();
        }

        void Back()
        {
            if (m_view != View.Frozen && m_stack.Count > 0)
                m_stack.RemoveAt(m_stack.Count - 1);
            m_view = m_stack.Count > 0 ? View.Object : View.Roots;
            m_filter = "";
            Rebuild();
        }

        void ShowFrozen()
        {
            m_view = View.Frozen;
            m_filter = "";
            Rebuild();
        }

        public void Refresh()
        {
            RefreshRows();
        }

        // ------------------------------------------------------------ rows
        void Rebuild()
        {
            m_all.Clear();
            if (m_view == View.Roots) BuildRoots();
            else if (m_view == View.Object) BuildObject(m_stack[m_stack.Count - 1]);
            else BuildFrozen();
            ApplyFilter();
        }

        void AddRoot(string title, object target)
        {
            if (target == null) return;
            m_all.Add(new Row
            {
                Key = title.ToLowerInvariant(),
                Text = () => title + "   >",
                Side = () => "",
                OnMain = () => Push(MakeNode(title, target, null))
            });
        }

        void BuildRoots()
        {
            AddRoot("Player", m_player);
            AddRoot("Entity", m_player.Entity);

            List<object> components = new List<object>();
            foreach (Component component in m_player.Entity.Components) components.Add(component);
            AddRoot("Components (" + components.Count + ")", components);

            AddRoot("PlayerData", Rf.Get(m_player, "PlayerData"));
            AddRoot("PlayerStats", Rf.Get(m_player, "PlayerStats"));
            AddRoot("Subsystems", Rf.Get(m_player.Project, "Subsystems"));
        }

        void BuildObject(Node node)
        {
            foreach (VarMember member in node.Members)
            {
                VarMember m = member;
                m_all.Add(new Row
                {
                    Key = m.Name.ToLowerInvariant(),
                    Text = () => m.Name + " = " + Fmt(SafeGet(node, m)),
                    Side = () => CanFreeze(node, m) ? (FindFrozen(node.Target, m) != null ? "[Frozen]" : "Freeze") : "",
                    OnMain = () => Activate(node, m),
                    OnSide = () => ToggleFreeze(node, m)
                });
            }
        }

        void BuildFrozen()
        {
            foreach (VarFrozen entry in m_launcher.Frozen)
            {
                VarFrozen f = entry;
                m_all.Add(new Row
                {
                    Key = f.Label.ToLowerInvariant(),
                    Text = () => f.Label + " = " + Fmt(f.Value),
                    Side = () => "Remove",
                    OnMain = () => EditFrozen(f),
                    OnSide = () =>
                    {
                        m_launcher.Frozen.Remove(f);
                        Rebuild();
                    }
                });
            }
        }

        void ApplyFilter()
        {
            m_shown.Clear();
            foreach (Row row in m_all)
            {
                if (m_filter.Length == 0 || row.Key.Contains(m_filter))
                    m_shown.Add(row);
            }
            m_page = 0;
            RefreshRows();
        }

        int PageCount()
        {
            return Math.Max(1, (m_shown.Count + PageSize - 1) / PageSize);
        }

        Row RowAt(int slot)
        {
            int index = m_page * PageSize + slot;
            return index < m_shown.Count ? m_shown[index] : null;
        }

        void RefreshRows()
        {
            if (m_page >= PageCount()) m_page = PageCount() - 1;

            for (int i = 0; i < PageSize; i++)
            {
                Row row = RowAt(i);
                if (row == null)
                {
                    m_rowPanels[i].IsVisible = false;
                    continue;
                }
                m_rowPanels[i].IsVisible = true;

                string text;
                string side;
                try { text = row.Text(); side = row.Side(); }
                catch (Exception) { text = "<error>"; side = ""; }

                m_main[i].Text = Trunc(text, 60);
                UiFont.Fit(m_main[i], m_main[i].Text);
                m_side[i].IsVisible = side.Length > 0;
                m_side[i].Text = side;
                UiFont.Fit(m_side[i], side);
            }

            m_pageLabel.Text = "Page " + (m_page + 1) + "/" + PageCount() + "   (" + m_shown.Count + " rows)"
                + (m_filter.Length == 0 ? "" : "   filter: " + m_filter);
            m_frozenButton.Text = "Frozen (" + m_launcher.Frozen.Count + ")";

            if (m_view == View.Roots) m_pathLabel.Text = "Home - pick something to inspect";
            else if (m_view == View.Frozen) m_pathLabel.Text = "Frozen values - tap a row to change its value";
            else m_pathLabel.Text = Trunc(PathText(), 90);
            UiFont.Fit(m_pathLabel, m_pathLabel.Text);
            UiFont.Fit(m_pageLabel, m_pageLabel.Text);
        }

        // ------------------------------------------------------------ editing
        void EditValue(Type type, object current, Action<object> commit)
        {
            if (type == typeof(bool))
            {
                commit(!(current is bool b && b));
                return;
            }

            if (type.IsEnum)
            {
                Array values = Enum.GetValues(type);
                if (values.Length == 0) return;
                int index = Array.IndexOf(values, current);
                commit(values.GetValue((index + 1) % values.Length));
                return;
            }

            string initial = current == null ? "" : System.Convert.ToString(current, CultureInfo.InvariantCulture);
            DialogsManager.ShowDialog(m_player.GuiWidget, new TextBoxDialog("Edit value (" + type.Name + ")", initial, 40, text =>
            {
                if (TryParse(type, text, out object result)) commit(result);
                else Msg("Invalid " + type.Name);
            }));
        }

        void Activate(Node node, VarMember member)
        {
            object value = SafeGet(node, member);
            if (value == Failed)
            {
                Msg("Cannot read this value");
                return;
            }

            Type type = EffectiveType(member, value);
            if (IsEditable(type))
            {
                if (member.Set == null)
                {
                    Msg("Read-only value");
                    return;
                }
                EditValue(type, value, newValue =>
                {
                    try
                    {
                        member.Set(node.Target, newValue);
                        if (node.WriteBack != null) node.WriteBack(node.Target);
                    }
                    catch (Exception e)
                    {
                        Msg("Failed: " + Short(e));
                    }
                    RefreshRows();
                });
                return;
            }

            if (value == null)
            {
                Msg("null");
                return;
            }

            Action<object> writeBack = null;
            if (value.GetType().IsValueType && member.Set != null)
            {
                writeBack = newValue =>
                {
                    member.Set(node.Target, newValue);
                    if (node.WriteBack != null) node.WriteBack(node.Target);
                };
            }
            Push(MakeNode(member.Name, value, writeBack));
        }

        // ------------------------------------------------------------ freeze
        bool CanFreeze(Node node, VarMember member)
        {
            if (node.WriteBack != null || member.Set == null) return false;
            object value = SafeGet(node, member);
            return value != Failed && IsEditable(EffectiveType(member, value));
        }

        VarFrozen FindFrozen(object owner, VarMember member)
        {
            foreach (VarFrozen f in m_launcher.Frozen)
            {
                if (ReferenceEquals(f.Owner, owner) && f.Member.Name == member.Name) return f;
            }
            return null;
        }

        void ToggleFreeze(Node node, VarMember member)
        {
            VarFrozen existing = FindFrozen(node.Target, member);
            if (existing != null)
            {
                m_launcher.Frozen.Remove(existing);
                Msg("Unfrozen: " + member.Name);
            }
            else
            {
                object value = SafeGet(node, member);
                if (value == Failed) return;
                m_launcher.Frozen.Add(new VarFrozen
                {
                    Owner = node.Target,
                    Member = member,
                    Value = value,
                    Label = PathText() + "." + member.Name
                });
                Msg("Frozen at " + Fmt(value));
            }
            RefreshRows();
        }

        void EditFrozen(VarFrozen frozen)
        {
            Type type = EffectiveType(frozen.Member, frozen.Value);
            if (!IsEditable(type)) return;
            EditValue(type, frozen.Value, newValue =>
            {
                frozen.Value = newValue;
                RefreshRows();
            });
        }

        // ------------------------------------------------------------ update
        public void Update()
        {
            if (m_back.IsClicked) { Back(); return; }
            if (m_home.IsClicked) { Home(); return; }
            if (m_frozenButton.IsClicked) { ShowFrozen(); return; }

            if (m_search.IsClicked)
            {
                DialogsManager.ShowDialog(m_player.GuiWidget, new TextBoxDialog("Filter by name", m_filter, 30, text =>
                {
                    m_filter = (text ?? "").Trim().ToLowerInvariant();
                    ApplyFilter();
                }));
            }

            if (m_prev.IsClicked && m_page > 0)
            {
                m_page--;
                RefreshRows();
            }
            if (m_next.IsClicked && m_page < PageCount() - 1)
            {
                m_page++;
                RefreshRows();
            }

            for (int i = 0; i < PageSize; i++)
            {
                if (m_main[i].IsClicked)
                {
                    Row row = RowAt(i);
                    if (row != null && row.OnMain != null) row.OnMain();
                    return;
                }
                if (m_side[i].IsClicked)
                {
                    Row row = RowAt(i);
                    if (row != null && row.OnSide != null) row.OnSide();
                    return;
                }
            }

            // live values: refresh the visible rows a few times per second
            if (++m_tick % 20 == 0) RefreshRows();
        }
    }
}
