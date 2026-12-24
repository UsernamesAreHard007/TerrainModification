using System;
using System.Collections;
using System.Collections.Generic;
using System.Data;
using System.Drawing;
using System.Linq;
using System.Reflection;
using System.Windows.Forms;
using AuroraPatch;
using HarmonyLib;

namespace TerrainModificationMod
{
    // AuroraPatch derives Patch.Name from GetType().Name and Patch.Folder from
    // <AuroraDir>\Patches\<Name>, so this class name must match the deploy folder.
    public class TerrainModification : AuroraPatch.Patch
    {
        public override string Description =>
            "Adds a terrain dropdown and Apply button to the Economics window's Environment tab. The dropdown lists " +
            "the terrain types Aurora itself considers valid for the selected colony's body (same base terrain type), " +
            "and Apply switches to the chosen one instantly for 10,000 wealth. Hidden while Spacemaster mode is on.";

        public override IEnumerable<string> Dependencies => new List<string>();

        protected override void Loaded(Harmony harmony)
        {
            TerrainChanger.Owner = this;
            TerrainChanger.AuroraDir = System.IO.Path.GetDirectoryName(AuroraExecutablePath);
            TerrainChanger.InstallWealthCategory();
        }

        protected override void Started()
        {
            // Everything that touches WinForms controls has to run on the UI thread.
            InvokeOnUIThread((Action)TerrainChanger.StartUi, new object[0]);
        }
    }

    // ------------------------------------------------------------------------------------------------------------
    // Everything below reaches into Aurora by reflection, so this file does not compile against Aurora.exe at all.
    // The handful of Aurora-internal (obfuscated) names it needs are listed once, in Names, and every one of them is
    // checked when the Economics window first appears. If a future Aurora build changes any of them, the log says
    // exactly which one is missing and the mod switches itself off instead of misbehaving.
    // ------------------------------------------------------------------------------------------------------------

    /// <summary>The Aurora 3.3.1 names this mod depends on (class names are discovered from the fields below).</summary>
    internal static class Names
    {
        // The Economics window (found by its "chkAddGas" control, not by class name):
        public const string FormSelectedColony = "e";      // field: the selected colony (population)
        public const string FormGame = "a";                // field: the game-data object

        public const string ColonyBody = "aa";             // colony -> its system body
        public const string ColonyRace = "l";              // colony -> its race (empire)

        public const string BodyTerrain = "t";             // body's current terrain
        public const string BodyValidTerrains = "e";       // method (bool includeFallback, bool sameBaseOnly) -> List<terrain>

        public const string RaceWealth = "as";             // the empire's wealth balance (decimal)
        public const string RaceExpense = "cj";            // method (decimal, wealthUse): subtract wealth + ledger entry

        public const string GameWealthUses = "c1";         // Dictionary<wealthUseEnum, wealthUse>
        public const string GameSpacemaster = "hi";        // bool: Spacemaster mode is on

        public const string FallbackRefresh = "h";         // the window's "redraw the selected colony" method
    }

    /// <summary>Resolved, validated handles into Aurora's internals.</summary>
    internal sealed class Binding
    {
        public Type Form, Colony, Body, Terrain, Race, Game, WealthUse, WealthUseKey;
        public FieldInfo FormColony, FormGame, ColonyBody, ColonyRace, BodyTerrain, RaceWealth, GameWealthUses, GameSpacemaster;
        public PropertyInfo ColonyName, TerrainName;
        public MethodInfo ValidTerrains, RaceExpense, FormRefresh;

        private const BindingFlags Inst = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

        public static Binding Resolve(Type formType, out string problem)
        {
            var problems = new List<string>();
            var b = new Binding { Form = formType };

            b.FormColony = Field(formType, Names.FormSelectedColony, problems, "Economics window");
            b.FormGame = Field(formType, Names.FormGame, problems, "Economics window");

            if (b.FormColony != null)
            {
                b.Colony = b.FormColony.FieldType;
                b.ColonyName = b.Colony.GetProperty("PopName", Inst);
                if (b.ColonyName == null || b.ColonyName.PropertyType != typeof(string))
                    problems.Add("the selected-colony field '" + Names.FormSelectedColony + "' is not a colony type (no PopName property)");
                b.ColonyBody = Field(b.Colony, Names.ColonyBody, problems, "colony");
                b.ColonyRace = Field(b.Colony, Names.ColonyRace, problems, "colony");
            }

            if (b.ColonyBody != null)
            {
                b.Body = b.ColonyBody.FieldType;
                b.BodyTerrain = Field(b.Body, Names.BodyTerrain, problems, "system body");
                b.ValidTerrains = b.Body.GetMethod(Names.BodyValidTerrains, Inst, null, new[] { typeof(bool), typeof(bool) }, null);
                if (b.ValidTerrains == null)
                    problems.Add("system body has no method " + Names.BodyValidTerrains + "(bool, bool) (the game's valid-terrain list)");
                else if (!typeof(IEnumerable).IsAssignableFrom(b.ValidTerrains.ReturnType))
                    problems.Add("system body method " + Names.BodyValidTerrains + "(bool, bool) does not return a list");
            }

            if (b.BodyTerrain != null)
            {
                b.Terrain = b.BodyTerrain.FieldType;
                b.TerrainName = b.Terrain.GetProperty("Name", Inst);
                if (b.TerrainName == null || b.TerrainName.PropertyType != typeof(string))
                    problems.Add("the terrain type has no Name property");
            }

            if (b.ColonyRace != null)
            {
                b.Race = b.ColonyRace.FieldType;
                b.RaceWealth = Field(b.Race, Names.RaceWealth, problems, "race");
                if (b.RaceWealth != null && b.RaceWealth.FieldType != typeof(decimal))
                    problems.Add("race field '" + Names.RaceWealth + "' is not a decimal (wealth)");
            }

            if (b.FormGame != null)
            {
                b.Game = b.FormGame.FieldType;
                b.GameSpacemaster = Field(b.Game, Names.GameSpacemaster, problems, "game data");
                if (b.GameSpacemaster != null && b.GameSpacemaster.FieldType != typeof(bool))
                    problems.Add("game field '" + Names.GameSpacemaster + "' is not a bool (Spacemaster flag)");
                b.GameWealthUses = Field(b.Game, Names.GameWealthUses, problems, "game data");
                if (b.GameWealthUses != null)
                {
                    Type ft = b.GameWealthUses.FieldType;
                    if (!ft.IsGenericType || ft.GetGenericArguments().Length != 2 || !ft.GetGenericArguments()[0].IsEnum)
                        problems.Add("game field '" + Names.GameWealthUses + "' is not a Dictionary<enum, wealth use>");
                    else
                    {
                        b.WealthUseKey = ft.GetGenericArguments()[0];
                        b.WealthUse = ft.GetGenericArguments()[1];
                    }
                }
            }

            if (b.Race != null && b.WealthUse != null)
            {
                b.RaceExpense = b.Race.GetMethod(Names.RaceExpense, Inst, null, new[] { typeof(decimal), b.WealthUse }, null);
                if (b.RaceExpense == null)
                    problems.Add("race has no method " + Names.RaceExpense + "(decimal, wealth use)");
                else if (!CallsDecimalOperator(b.RaceExpense, "op_Subtraction"))
                    problems.Add("race method " + Names.RaceExpense + " does not subtract wealth (it may be income, not expense). " +
                                 "Refusing to use it, so the player could never be paid by mistake");
            }

            if (b.Body != null && b.Colony != null)
                b.FormRefresh = FindRefresh(formType, b.Body, b.Colony);
            if (b.FormRefresh == null)
                b.FormRefresh = formType.GetMethod(Names.FallbackRefresh, Inst, null, Type.EmptyTypes, null);

            problem = problems.Count == 0 ? null : string.Join("; ", problems);
            return problems.Count == 0 ? b : null;
        }

        private static FieldInfo Field(Type type, string name, List<string> problems, string what)
        {
            FieldInfo f = null;
            for (Type t = type; t != null && f == null; t = t.BaseType)
                f = t.GetField(name, Inst | BindingFlags.DeclaredOnly);
            if (f == null) problems.Add(what + " has no field '" + name + "'");
            return f;
        }

        // ---- IL helpers (so we can check what a method really does, not just what it is called) ----

        private static List<MethodBase> CalledMethods(MethodBase method)
        {
            var result = new List<MethodBase>();
            MethodBody body;
            try { body = method.GetMethodBody(); } catch { return result; }
            if (body == null) return result;
            byte[] il = body.GetILAsByteArray();
            if (il == null) return result;
            for (int i = 0; i + 4 < il.Length; i++)
            {
                if (il[i] != 0x28 && il[i] != 0x6F) continue;                 // call / callvirt
                int token = BitConverter.ToInt32(il, i + 1);
                int table = token >> 24;
                if (table != 0x06 && table != 0x0A && table != 0x2B) continue; // MethodDef / MemberRef / MethodSpec
                try { result.Add(method.Module.ResolveMethod(token)); } catch { }
            }
            return result;
        }

        private static bool CallsDecimalOperator(MethodInfo method, string operatorName)
        {
            return CalledMethods(method).Any(m => m.DeclaringType == typeof(decimal) && m.Name == operatorName);
        }

        /// <summary>The window's "redraw the selected colony" method: the parameterless void method that calls the body's
        /// environment-list builder (body.X(ListView, colony, bool)).</summary>
        private static MethodInfo FindRefresh(Type form, Type body, Type colony)
        {
            MethodInfo best = null;
            int bestSize = -1;
            foreach (MethodInfo m in form.GetMethods(Inst | BindingFlags.DeclaredOnly))
            {
                if (m.ReturnType != typeof(void) || m.GetParameters().Length != 0) continue;
                bool callsBuilder = CalledMethods(m).Any(c =>
                {
                    if (c.DeclaringType != body) return false;
                    ParameterInfo[] ps = c.GetParameters();
                    return ps.Length == 3 && ps[0].ParameterType == typeof(ListView) && ps[1].ParameterType == colony && ps[2].ParameterType == typeof(bool);
                });
                if (!callsBuilder) continue;
                int size;
                try { size = m.GetMethodBody().GetILAsByteArray().Length; } catch { size = 0; }
                if (size > bestSize) { best = m; bestSize = size; }
            }
            return best;
        }
    }

    public static class TerrainChanger
    {
        // ------------------------------------------------------------------ settings

        /// <summary>Wealth charged for each terrain change.</summary>
        public const decimal Cost = 10000m;

        /// <summary>Also offer Aurora's "fallback" terrains (plain Barren / Mountain / Rift Valley). Aurora only uses them when
        /// nothing better fits a body, so by default they are not offered.</summary>
        public const bool IncludeFallbackTerrains = false;

        /// <summary>DIM_WealthUse ID for the expense line on the Wealth screen. Aurora 3.3.1's own IDs run 1-55, so 61 is this
        /// mod's own row. It is stored in the wealth ledger of saved games: don't change it once you have terrain changes recorded.</summary>
        public const int WealthUseId = 61;
        public const string WealthUseName = "Terrain Modification";
        public const double WealthUseDisplayOrder = 27.5;

        // ------------------------------------------------------------------ state

        internal static AuroraPatch.Patch Owner;
        internal static string AuroraDir;

        private const string ComboName = "cboTerrainChange";
        private const string ButtonName = "btnTerrainApply";
        private const string LabelName = "lblTerrainChange";

        private static Timer _timer;
        private static Binding _binding;
        private static bool _disabled;
        private static bool _loggedError;
        private static bool _loggedLayout;
        private static readonly HashSet<string> _listErrors = new HashSet<string>();
        private static bool _rebuildingList;
        private sealed class AppliedChange { public object Body, Terrain; public string Colony, TerrainName; public int TicksLeft; }
        private static readonly List<AppliedChange> _applied = new List<AppliedChange>();
        private const int WatchTicks = 240;        // 240 x 500 ms = two minutes
        private static string _lastStateKey;
        private static int _stateLogs;
        private static ToolTip _tip;
        private static Button _referenceButton;

        /// <summary>One shared tooltip, created lazily so it is always made on the UI thread.</summary>
        private static ToolTip Tip { get { return _tip ?? (_tip = new ToolTip()); } }

        // ------------------------------------------------------------------ wealth category

        /// <summary>Adds the "Terrain Modification" expense category to DIM_WealthUse. Aurora reads that table when a game is
        /// loaded, so the first time this mod is installed, restart Aurora once and load the game again.</summary>
        internal static void InstallWealthCategory()
        {
            string dbPath = System.IO.Path.Combine(AuroraDir ?? AppDomain.CurrentDomain.BaseDirectory, "AuroraDB.db");
            if (!System.IO.File.Exists(dbPath))
            {
                Owner.LogError("[TerrainModification] AuroraDB.db not found at " + dbPath + ". The wealth category was not created.");
                return;
            }
            try
            {
                // Aurora's SQLite is used through the standard ADO.NET interfaces, found at run time, so this mod has no
                // build-time dependency on System.Data.SQLite.
                Type connType = FindType("System.Data.SQLite.SQLiteConnection");
                if (connType == null) throw new InvalidOperationException("System.Data.SQLite is not loaded");
                using (var conn = (IDbConnection)Activator.CreateInstance(connType, "Data Source=" + dbPath + ";Version=3;"))
                {
                    conn.Open();
                    using (IDbCommand cmd = conn.CreateCommand())
                    {
                        cmd.CommandText = "INSERT OR REPLACE INTO DIM_WealthUse (WealthUseID, Description, Income, DisplayOrder) " +
                                          "VALUES (@id, @name, 0, @order);";
                        AddParameter(cmd, "@id", WealthUseId);
                        AddParameter(cmd, "@name", WealthUseName);
                        AddParameter(cmd, "@order", WealthUseDisplayOrder);
                        cmd.ExecuteNonQuery();
                    }
                }
                Owner.LogInfo("[TerrainModification] Wealth category '" + WealthUseName + "' (ID " + WealthUseId + ") ready.");
            }
            catch (Exception e)
            {
                Owner.LogError("[TerrainModification] Could not write DIM_WealthUse: " + e);
            }
        }

        private static void AddParameter(IDbCommand cmd, string name, object value)
        {
            IDbDataParameter p = cmd.CreateParameter();
            p.ParameterName = name;
            p.Value = value;
            cmd.Parameters.Add(p);
        }

        private static Type FindType(string fullName)
        {
            foreach (Assembly a in AppDomain.CurrentDomain.GetAssemblies())
            {
                Type t = a.GetType(fullName, false);
                if (t != null) return t;
            }
            try { return Assembly.Load("System.Data.SQLite").GetType(fullName, false); } catch { return null; }
        }

        // ------------------------------------------------------------------ the dropdown's contents

        private class Choice
        {
            public object Terrain;
            public string Name;
            public bool IsCurrent;
            public override string ToString() { return Name + (IsCurrent ? "  (current)" : ""); }
        }

        /// <summary>The terrains Aurora itself says are valid for this body. Aurora's body method takes two flags; the second
        /// (true) restricts the list to the body's own base terrain type (flat / mountain / rift valley), and the first is whether
        /// to include the fallback terrains. Aurora applies all its rules inside (temperature, hydrographics, oxygen, tectonics,
        /// required atmospheric and frozen gases, ...), so none of them are copied here.</summary>
        private static List<Choice> BuildChoices(object body)
        {
            var list = new List<Choice>();
            if (body == null) return list;

            object current = _binding.BodyTerrain.GetValue(body);
            object result = _binding.ValidTerrains.Invoke(body, new object[] { IncludeFallbackTerrains, true });
            var seen = new HashSet<object>();
            if (result != null)
                foreach (object terrain in (IEnumerable)result)
                    if (terrain != null && seen.Add(terrain))
                        list.Add(new Choice { Terrain = terrain, Name = (string)_binding.TerrainName.GetValue(terrain, null), IsCurrent = ReferenceEquals(terrain, current) });

            if (current != null && !list.Any(c => c.IsCurrent))
                list.Add(new Choice { Terrain = current, Name = (string)_binding.TerrainName.GetValue(current, null), IsCurrent = true });

            list.Sort((x, y) => string.Compare(x.Name, y.Name, StringComparison.OrdinalIgnoreCase));
            return list;
        }

        // ------------------------------------------------------------------ UI

        internal static void StartUi()
        {
            if (_timer != null) return;
            _timer = new Timer { Interval = 500 };
            _timer.Tick += (s, e) => Tick();
            _timer.Start();
            Owner.LogInfo("[TerrainModification] Version " + typeof(TerrainChanger).Assembly.GetName().Version + " loaded.");
            Owner.LogInfo("[TerrainModification] Watching for the Economics window.");
        }

        /// <summary>For two minutes after each Apply, check the terrain is still what was set. If anything else changes it (another
        /// mod, or Aurora's own code), say so in the log, naming old and new, instead of leaving a silent "it didn't stick".</summary>
        private static void CheckAppliedChanges()
        {
            if (_applied.Count == 0 || _binding == null) return;
            for (int i = _applied.Count - 1; i >= 0; i--)
            {
                AppliedChange a = _applied[i];
                object now = _binding.BodyTerrain.GetValue(a.Body);
                if (!ReferenceEquals(now, a.Terrain))
                {
                    string nowName = now == null ? "(none)" : (string)_binding.TerrainName.GetValue(now, null);
                    Owner.LogError(string.Format("[TerrainModification] {0}: the terrain you applied ({1}) was changed to {2} about {3} seconds later " +
                        "by something other than this mod. Another mod, or Aurora itself, is overwriting it.",
                        a.Colony, a.TerrainName, nowName, (WatchTicks - a.TicksLeft) / 2));
                    _applied.RemoveAt(i);
                }
                else if (--a.TicksLeft <= 0) _applied.RemoveAt(i);
            }
        }

        private static void Tick()
        {
            if (_disabled) return;
            try
            {
                CheckAppliedChanges();
                foreach (Form form in Application.OpenForms.Cast<Form>().ToList())
                {
                    Control gasCheck = FindByName(form, "chkAddGas");
                    if (gasCheck == null || gasCheck.Parent == null) continue;      // not the Economics window

                    if (_binding == null)
                    {
                        string problem;
                        _binding = Binding.Resolve(form.GetType(), out problem);
                        if (_binding == null)
                        {
                            _disabled = true;
                            Owner.LogError("[TerrainModification] This Aurora build does not match what the mod was written for, so " +
                                           "it switched itself off: " + problem + ".");
                            return;
                        }
                        Owner.LogInfo("[TerrainModification] Aurora internals verified (Economics window " + form.GetType().Name +
                                      ", colony " + _binding.Colony.Name + ", body " + _binding.Body.Name + ", race " + _binding.Race.Name +
                                      ", valid-terrain method " + _binding.Body.Name + "." + _binding.ValidTerrains.Name + ", refresh " +
                                      (_binding.FormRefresh == null ? "none" : _binding.FormRefresh.Name) + ").");
                    }
                    if (form.GetType() != _binding.Form) continue;
                    UpdateForm(form, gasCheck);
                }
            }
            catch (Exception e) { LogOnce("Tick threw (logged once): " + e); }
        }

        private static Control FindByName(Control root, string name)
        {
            Control[] hits = root.Controls.Find(name, true);
            return hits.Length > 0 ? hits[0] : null;
        }

        private static IEnumerable<Control> AllControls(Control root)
        {
            foreach (Control c in root.Controls)
            {
                yield return c;
                foreach (Control d in AllControls(c)) yield return d;
            }
        }

        private static void UpdateForm(Form form, Control gasCheck)
        {
            // Aurora's top row is a FlowLayoutPanel, which re-arranges its children itself. Anything of ours placed inside it gets
            // shoved around (flicker), so our controls live in the first ancestor that does no auto-layout and sit over the row.
            Control maxAtm = FindByName(form, "label10");
            Control row = maxAtm != null && maxAtm.Parent != null ? maxAtm.Parent : gasCheck.Parent;
            Control host = row;
            while (host.Parent != null && (host is FlowLayoutPanel || host is TableLayoutPanel)) host = host.Parent;

            var combo = host.Controls[ComboName] as ComboBox;
            var button = host.Controls[ButtonName] as Button;
            if (combo == null || button == null)
            {
                BuildControls(form, host, row, gasCheck, maxAtm as Label);
                combo = host.Controls[ComboName] as ComboBox;
                button = host.Controls[ButtonName] as Button;
                if (combo == null || button == null) return;
            }

            // Spacemaster mode adds its own controls to this row. Hide ours while it is on.
            object game = _binding.FormGame.GetValue(form);
            bool spacemaster = game != null && (bool)_binding.GameSpacemaster.GetValue(game);
            Control[] ours = { host.Controls[LabelName], combo, button };
            foreach (Control c in ours)
                if (c != null && c.Visible == spacemaster) c.Visible = !spacemaster;
            if (spacemaster) return;

            PositionControls(form, host);

            object colony = _binding.FormColony.GetValue(form);
            object body = colony == null ? null : _binding.ColonyBody.GetValue(colony);
            object race = colony == null ? null : _binding.ColonyRace.GetValue(colony);

            RefreshChoices(combo, body);
            UpdateButton(combo, button, colony, race);
        }

        private enum ApplyState { Ready, NoColony, NoTerrains, NothingPicked, PickedCurrent, TooPoor }

        /// <summary>
        /// The Apply button, painted by the mod itself so its two states are unmistakable under any theme. (A flat button drawn by
        /// Windows renders its disabled text in a dark grey, which on Aurora's near-black theme is practically invisible: it looked
        /// permanently "greyed" whether or not it could be used.) Ready = green with white text; not ready = the theme's own
        /// colours, dimmed but readable. The text itself says what is missing.
        /// </summary>
        private sealed class ApplyButton : Button
        {
            private bool _hot, _down;

            public ApplyButton()
            {
                SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                         ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            }

            protected override void OnMouseEnter(EventArgs e) { _hot = true; Invalidate(); base.OnMouseEnter(e); }
            protected override void OnMouseLeave(EventArgs e) { _hot = false; _down = false; Invalidate(); base.OnMouseLeave(e); }
            protected override void OnMouseDown(MouseEventArgs e) { if (e.Button == MouseButtons.Left) { _down = true; Invalidate(); } base.OnMouseDown(e); }
            protected override void OnMouseUp(MouseEventArgs e) { _down = false; Invalidate(); base.OnMouseUp(e); }
            protected override void OnEnabledChanged(EventArgs e) { Invalidate(); base.OnEnabledChanged(e); }
            protected override void OnTextChanged(EventArgs e) { Invalidate(); base.OnTextChanged(e); }

            internal static Color Blend(Color from, Color to, double amount)
            {
                return Color.FromArgb(
                    (int)Math.Round(from.R + (to.R - from.R) * amount),
                    (int)Math.Round(from.G + (to.G - from.G) * amount),
                    (int)Math.Round(from.B + (to.B - from.B) * amount));
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                Color themeBack = BackColor.A == 0 && Parent != null ? Parent.BackColor : BackColor;
                Color themeFore = ForeColor;
                Color fill, text, border;
                if (Enabled)
                {
                    fill = _down ? Color.FromArgb(28, 96, 44) : _hot ? Color.FromArgb(54, 150, 76) : Color.FromArgb(40, 124, 60);
                    text = Color.White;
                    border = Color.FromArgb(140, 220, 160);
                }
                else
                {
                    fill = themeBack;
                    text = Blend(themeFore, themeBack, 0.45);      // clearly legible, clearly dimmer than the live state
                    border = Blend(themeFore, themeBack, 0.65);
                }

                Graphics g = e.Graphics;
                using (var brush = new SolidBrush(fill)) g.FillRectangle(brush, ClientRectangle);
                using (var pen = new Pen(border)) g.DrawRectangle(pen, 0, 0, Width - 1, Height - 1);
                TextRenderer.DrawText(g, Text, Font, ClientRectangle, text,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
            }
        }

        /// <summary>Every text the button can show, used to size it once so it never needs to move.</summary>
        private static readonly string[] AllStatusTexts =
        {
            "Apply (10k Wealth)", "No colony", "No valid terrain", "Pick a terrain", "Pick a new terrain",
            "Need 10k (have 999.9k)", "Need 10k (have 99.9m)"
        };

        private static string StatusText(ApplyState state, decimal wealth)
        {
            switch (state)
            {
                case ApplyState.Ready: return "Apply (" + ShortCost() + " Wealth)";
                case ApplyState.NoColony: return "No colony";
                case ApplyState.NoTerrains: return "No valid terrain";
                case ApplyState.NothingPicked: return "Pick a terrain";
                case ApplyState.PickedCurrent: return "Pick a new terrain";
                default: return "Need " + ShortCost() + " (have " + ShortAmount(wealth) + ")";
            }
        }

        /// <summary>1234 -> "1.2k", 8420000 -> "8.4m", 950 -> "950".</summary>
        private static string ShortAmount(decimal value)
        {
            if (value >= 1000000000m) return Trim(value / 1000000000m) + "b";
            if (value >= 1000000m) return Trim(value / 1000000m) + "m";
            if (value >= 1000m) return Trim(value / 1000m) + "k";
            return decimal.Truncate(value).ToString("0");
        }

        private static string Trim(decimal v) { return v.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture); }

        /// <summary>Works out whether Apply can be used right now and, if not, why. The reason is shown in the button's tooltip, and
        /// every change of state is written to AuroraPatch.log once (not every tick), so "why is it grey?" always has an answer.</summary>
        private static void UpdateButton(ComboBox combo, Button button, object colony, object race)
        {
            var chosen = combo.SelectedItem as Choice;
            decimal wealth = race == null ? 0m : (decimal)_binding.RaceWealth.GetValue(race);

            ApplyState state;
            string reason;
            if (colony == null) { state = ApplyState.NoColony; reason = "No colony is selected."; }
            else if (combo.Items.Count == 0) { state = ApplyState.NoTerrains; reason = "Aurora lists no valid terrain types for this body."; }
            else if (chosen == null) { state = ApplyState.NothingPicked; reason = "Pick a terrain from the dropdown."; }
            else if (chosen.IsCurrent) { state = ApplyState.PickedCurrent; reason = "Pick a terrain other than the current one (" + chosen.Name + ")."; }
            else if (wealth < Cost) { state = ApplyState.TooPoor; reason = "Not enough wealth: you have " + wealth.ToString("N0") + ", " + Cost.ToString("N0") + " needed."; }
            else { state = ApplyState.Ready; reason = "Change this body's terrain to " + chosen.Name + " for " + Cost.ToString("N0") + " wealth. Takes effect immediately."; }

            bool enabled = state == ApplyState.Ready;
            if (button.Enabled != enabled) button.Enabled = enabled;
            string label = StatusText(state, wealth);
            if (button.Text != label) button.Text = label;
            if (Tip.GetToolTip(button) != reason) Tip.SetToolTip(button, reason);

            string key = state + "|" + (chosen == null ? "" : chosen.Name) + "|" + combo.Items.Count;
            if (key != _lastStateKey && _stateLogs < 300)
            {
                _lastStateKey = key;
                _stateLogs++;
                Owner.LogInfo(string.Format("[TerrainModification] Apply is {0} ({1}). Colony: {2}; selected: {3}; {4} choice(s); wealth {5:N0}.",
                    enabled ? "ENABLED" : "disabled", state,
                    colony == null ? "none" : (string)_binding.ColonyName.GetValue(colony, null),
                    chosen == null ? "none" : chosen.Name, combo.Items.Count, wealth));
            }
        }

        /// <summary>The player changed the dropdown: update Apply immediately rather than waiting for the next timer tick.</summary>
        private static void OnSelectionChanged(Form form, ComboBox combo, Button button)
        {
            if (_rebuildingList || _binding == null) return;
            try
            {
                object colony = _binding.FormColony.GetValue(form);
                object race = colony == null ? null : _binding.ColonyRace.GetValue(colony);
                UpdateButton(combo, button, colony, race);
            }
            catch (Exception e) { LogOnce("Selection change threw (logged once): " + e); }
        }

        /// <summary>Rebuilds the dropdown only when the list of valid terrains (or the current terrain) has actually changed, and
        /// never while the user has the list open.</summary>
        private static void RefreshChoices(ComboBox combo, object body)
        {
            if (combo.DroppedDown) return;

            List<Choice> fresh;
            try { fresh = BuildChoices(body); }
            catch (Exception e)
            {
                // The game may be in the middle of updating the body; keep the list we have and try again next tick. If it keeps
                // failing, the player would otherwise see a dropdown that never fills, so say so (once).
                Exception root = e is System.Reflection.TargetInvocationException && e.InnerException != null ? e.InnerException : e;
                if (_listErrors.Count < 5 && _listErrors.Add(root.GetType().Name + ": " + root.Message))
                    Owner.LogError("[TerrainModification] Reading the valid-terrain list failed (each distinct error is logged once; will keep retrying): " + e);
                return;
            }

            var shown = combo.Items.Cast<Choice>().ToList();
            bool same = shown.Count == fresh.Count;
            for (int i = 0; same && i < fresh.Count; i++)
                same = ReferenceEquals(shown[i].Terrain, fresh[i].Terrain) && shown[i].IsCurrent == fresh[i].IsCurrent;
            if (same) return;

            var picked = combo.SelectedItem as Choice;
            object keep = picked == null ? null : picked.Terrain;
            string keepName = picked == null || picked.IsCurrent ? null : picked.Name;

            _rebuildingList = true;      // clearing / refilling fires SelectedIndexChanged; don't act on the half-built list
            try
            {
                combo.Items.Clear();
                int selected = -1, current = -1;
                for (int i = 0; i < fresh.Count; i++)
                {
                    combo.Items.Add(fresh[i]);
                    if (fresh[i].IsCurrent) current = i;
                    // Keep the player's pick: by object, or by name if the game handed back a different object for the same terrain.
                    if (!fresh[i].IsCurrent && (ReferenceEquals(fresh[i].Terrain, keep) || (keepName != null && fresh[i].Name == keepName))) selected = i;
                }
                if (selected < 0) selected = current;
                if (combo.Items.Count > 0) combo.SelectedIndex = Math.Max(0, selected);
                combo.Enabled = combo.Items.Count > 0;
            }
            finally { _rebuildingList = false; }
        }

        private static void BuildControls(Form form, Control host, Control row, Control gasCheck, Label sibling)
        {
            // Copy the look of Aurora's own controls, so ours follow whatever theme is loaded.
            ComboBox reference = row.Controls.OfType<ComboBox>().OrderBy(c => c.Left).FirstOrDefault();

            var label = new Label
            {
                Name = LabelName,
                Text = "Terrain:",
                AutoSize = true,
                Font = sibling != null ? sibling.Font : gasCheck.Font,
                ForeColor = sibling != null ? sibling.ForeColor : gasCheck.ForeColor,
                BackColor = Color.Transparent,
                Anchor = AnchorStyles.Top | AnchorStyles.Left,
            };

            var combo = new ComboBox
            {
                Name = ComboName,
                DropDownStyle = ComboBoxStyle.DropDownList,
                Width = 260,
                Font = reference != null ? reference.Font : gasCheck.Font,
                ForeColor = reference != null ? reference.ForeColor : gasCheck.ForeColor,
                BackColor = reference != null ? reference.BackColor : row.BackColor,
                FlatStyle = reference != null ? reference.FlatStyle : FlatStyle.Standard,
                Anchor = AnchorStyles.Top | AnchorStyles.Left,
            };

            var button = new ApplyButton
            {
                Name = ButtonName,
                Text = "Apply (" + ShortCost() + " Wealth)",
                AutoSize = false,
                Padding = Padding.Empty,
                Margin = Padding.Empty,
                TextAlign = ContentAlignment.MiddleCenter,
                Font = gasCheck.Font,
                ForeColor = gasCheck.ForeColor,
                BackColor = row.BackColor,
                FlatStyle = FlatStyle.Flat,
                UseVisualStyleBackColor = false,
                Enabled = false,
                Anchor = AnchorStyles.Top | AnchorStyles.Left,
            };
            button.FlatAppearance.BorderColor = gasCheck.ForeColor;
            CopyButtonLook(button, FindReferenceButton(form, host), gasCheck, row);
            button.Click += (s, e) => OnApply(form, combo);
            combo.SelectedIndexChanged += (s, e) => OnSelectionChanged(form, combo, button);

            int widest = 0, tallest = 0;
            foreach (string t in AllStatusTexts)
            {
                Size m = TextRenderer.MeasureText(t, button.Font);
                widest = Math.Max(widest, m.Width);
                tallest = Math.Max(tallest, m.Height);
            }
            button.Width = widest + 18;
            button.Height = Math.Max(Math.Max(combo.Height, tallest + 8), 22);

            host.Controls.Add(label);
            host.Controls.Add(combo);
            host.Controls.Add(button);
            label.BringToFront();
            combo.BringToFront();
            button.BringToFront();

            host.SizeChanged += (s, e) => PositionControls(form, host);
            if (row != host) row.SizeChanged += (s, e) => PositionControls(form, host);

            Tip.SetToolTip(button, "Pick a terrain from the dropdown.");
            Tip.SetToolTip(combo, "The terrain types Aurora considers valid for this body (same base terrain type).");
            Owner.LogInfo("[TerrainModification] Added the terrain controls to the Environment tab.");
        }

        /// <summary>One of Aurora's own buttons in this window (preferably on the same tab) to copy the look from, so ours is drawn the
        /// way the game draws its buttons under the active theme: the same enabled and disabled appearance.</summary>
        private static Button FindReferenceButton(Form form, Control host)
        {
            if (_referenceButton != null && !_referenceButton.IsDisposed && _referenceButton.FindForm() == form) return _referenceButton;

            Button any = null, sameTab = null;
            foreach (Control c in AllControls(form))
            {
                Button b = c as Button;
                if (b == null || b.Name == ButtonName || b.Name.Length == 0) continue;
                if (any == null) any = b;
                for (Control p = b.Parent; p != null; p = p.Parent)
                    if (p == host) { sameTab = b; break; }
                if (sameTab != null) break;
            }
            _referenceButton = sameTab ?? any;
            return _referenceButton;
        }

        /// <summary>Copies the visual style of Aurora's own button onto ours (only touching properties that differ). Falls back to
        /// the colours of the row's check box and background if the window has no other button.</summary>
        private static void CopyButtonLook(Button button, Button reference, Control gasCheck, Control row)
        {
            if (reference == null)
            {
                if (gasCheck != null && button.ForeColor != gasCheck.ForeColor)
                {
                    button.ForeColor = gasCheck.ForeColor;
                    button.FlatAppearance.BorderColor = gasCheck.ForeColor;
                }
                if (button.BackColor != row.BackColor) button.BackColor = row.BackColor;
                return;
            }

            if (button.BackColor != reference.BackColor) button.BackColor = reference.BackColor;
            if (button.ForeColor != reference.ForeColor) button.ForeColor = reference.ForeColor;
            if (!button.Font.Equals(reference.Font)) button.Font = reference.Font;
        }

        /// <summary>"10k" for round thousands, otherwise the plain number.</summary>
        private static string ShortCost()
        {
            return Cost >= 1000m && Cost % 1000m == 0m ? (Cost / 1000m).ToString("0") + "k" : Cost.ToString("N0");
        }

        /// <summary>Lays out [Terrain:] [dropdown] [Apply] over Aurora's top row, copying the geometry of its own "Maximum Atm" label
        /// and gas dropdown, right-aligned to the row's live width. Runs every tick and on resize; it only touches a property
        /// when it actually differs, and re-copies colours each time so a theme change shows up immediately.</summary>
        private static void PositionControls(Form form, Control host)
        {
            var label = host.Controls[LabelName] as Label;
            var combo = host.Controls[ComboName] as ComboBox;
            var button = host.Controls[ButtonName] as Button;
            if (label == null || combo == null || button == null) return;

            Label maxAtm = FindByName(form, "label10") as Label;
            Control gasCheck = FindByName(form, "chkAddGas");
            Control row = maxAtm != null ? maxAtm.Parent : gasCheck == null ? null : gasCheck.Parent;
            if (row == null || row.ClientSize.Width < 300) return;     // not laid out yet

            Point origin = Point.Empty;                                // where the row sits inside our host
            for (Control c = row; c != null && c != host; c = c.Parent) origin.Offset(c.Location);

            ComboBox gasCombo = row.Controls.OfType<ComboBox>().OrderBy(c => c.Left).FirstOrDefault();

            if (maxAtm != null)
            {
                if (label.AutoSize != maxAtm.AutoSize) label.AutoSize = maxAtm.AutoSize;
                if (label.TextAlign != maxAtm.TextAlign) label.TextAlign = maxAtm.TextAlign;
                if (label.Padding != maxAtm.Padding) label.Padding = maxAtm.Padding;
                if (!label.Font.Equals(maxAtm.Font)) label.Font = maxAtm.Font;
                if (!maxAtm.AutoSize && label.Size != maxAtm.Size) label.Size = maxAtm.Size;
                if (label.ForeColor != maxAtm.ForeColor) label.ForeColor = maxAtm.ForeColor;
            }
            if (gasCombo != null)
            {
                if (combo.ForeColor != gasCombo.ForeColor) combo.ForeColor = gasCombo.ForeColor;
                if (combo.BackColor != gasCombo.BackColor) combo.BackColor = gasCombo.BackColor;
            }
            CopyButtonLook(button, FindReferenceButton(form, host), gasCheck, row);

            int labelTop = origin.Y + (maxAtm != null ? maxAtm.Top : 6);
            int comboTop = origin.Y + (gasCombo != null ? gasCombo.Top : 6);

            int buttonH = Math.Max(Math.Max(combo.Height, 22), button.Height);
            if (button.Height != buttonH) button.Height = buttonH;

            const int margin = 8, gap = 8;
            int rightEdge = origin.X + row.ClientSize.Width;
            int buttonLeft = rightEdge - margin - button.Width;
            int comboLeft = buttonLeft - gap - combo.Width;
            int labelLeft = comboLeft - gap - (label.AutoSize ? label.PreferredWidth : label.Width);

            SetLocation(button, buttonLeft, comboTop + (combo.Height - button.Height) / 2);
            SetLocation(combo, comboLeft, comboTop);
            SetLocation(label, labelLeft, labelTop);

            if (!_loggedLayout)
            {
                _loggedLayout = true;
                Owner.LogInfo(string.Format("[TerrainModification] Layout: row {0} {1}x{2}, host {3} {4}x{5}; controls placed at ({6},{7}) / ({8},{9}) / ({10},{11}).",
                    row.GetType().Name, row.Width, row.Height, host.GetType().Name, host.Width, host.Height,
                    label.Left, label.Top, combo.Left, combo.Top, button.Left, button.Top));
            }
        }

        private static void SetLocation(Control c, int x, int y)
        {
            if (c.Left != x || c.Top != y) c.Location = new Point(x, y);
        }

        // ------------------------------------------------------------------ apply

        private static void OnApply(Form form, ComboBox combo)
        {
            try
            {
                var chosen = combo.SelectedItem as Choice;
                object colony = _binding.FormColony.GetValue(form);
                object body = colony == null ? null : _binding.ColonyBody.GetValue(colony);
                object race = colony == null ? null : _binding.ColonyRace.GetValue(colony);
                object game = _binding.FormGame.GetValue(form);
                if (chosen == null || body == null || race == null || game == null || chosen.IsCurrent) return;

                // Re-check everything at the moment of applying, not just when the list was built.
                if (!BuildChoices(body).Any(c => ReferenceEquals(c.Terrain, chosen.Terrain)))
                {
                    MessageBox.Show("That terrain is no longer valid for this body.", "Terrain Modification");
                    return;
                }
                if ((decimal)_binding.RaceWealth.GetValue(race) < Cost)
                {
                    MessageBox.Show("Not enough wealth: " + Cost.ToString("N0") + " required.", "Terrain Modification");
                    return;
                }

                // Pay through Aurora's own ledger (the race method subtracts the wealth and records an expense entry under our
                // category). If the category isn't loaded yet, still charge, unlogged.
                object use = null;
                var uses = _binding.GameWealthUses.GetValue(game) as IDictionary;
                object key = Enum.ToObject(_binding.WealthUseKey, WealthUseId);
                if (uses != null && uses.Contains(key)) use = uses[key];
                if (use != null) _binding.RaceExpense.Invoke(race, new object[] { Cost, use });
                else
                {
                    _binding.RaceWealth.SetValue(race, (decimal)_binding.RaceWealth.GetValue(race) - Cost);
                    LogOnce("Wealth category " + WealthUseId + " isn't loaded, so the cost was charged but not itemised. " +
                            "Restart Aurora once and load the game again.");
                }

                // The change itself. Aurora's own Spacemaster editor does exactly this (body.terrain = chosen), and the game's save
                // routine writes every body's terrain back to the database, so nothing else is needed to make it stick.
                string before = (string)_binding.TerrainName.GetValue(_binding.BodyTerrain.GetValue(body), null);
                _binding.BodyTerrain.SetValue(body, chosen.Terrain);
                _applied.RemoveAll(x => ReferenceEquals(x.Body, body));
                _applied.Add(new AppliedChange
                {
                    Body = body, Terrain = chosen.Terrain, TerrainName = chosen.Name, TicksLeft = WatchTicks,
                    Colony = (string)_binding.ColonyName.GetValue(colony, null)
                });

                Owner.LogInfo(string.Format("[TerrainModification] {0}: terrain {1} -> {2} for {3:N0} wealth.",
                    _binding.ColonyName.GetValue(colony, null), before, chosen.Name, Cost));

                RefreshWindow(form);

                // Rebuild the dropdown now, so the terrain just applied is marked "(current)" and Apply goes grey straight away
                // instead of showing "ready" for it until the next timer tick.
                RefreshChoices(combo, body);
                OnSelectionChanged(form, combo, (Button)combo.Parent.Controls[ButtonName]);
            }
            catch (Exception e)
            {
                LogOnce("Apply threw (logged once): " + e);
                MessageBox.Show("Terrain change failed; see AuroraPatch.log.", "Terrain Modification");
            }
        }

        /// <summary>Redraws the selected colony's view by calling Aurora's own refresh method.</summary>
        private static void RefreshWindow(Form form)
        {
            try { if (_binding.FormRefresh != null) _binding.FormRefresh.Invoke(form, null); }
            catch (Exception e) { LogOnce("Window refresh failed (the change itself was applied): " + e); }
        }

        private static void LogOnce(string message)
        {
            if (_loggedError || Owner == null) return;
            _loggedError = true;
            Owner.LogError("[TerrainModification] " + message);
        }
    }
}
