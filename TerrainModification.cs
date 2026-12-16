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

        /// <summary>DIM_WealthUse ID for the expense line on the Wealth screen. 3.3.1's own IDs run 1-55;
        /// 60 is used by Idle Construction Wealth.</summary>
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
            Owner.LogInfo("[TerrainModification] Watching for the Economics window.");
        }

        private static void Tick()
        {
            if (_disabled) return;
            try
            {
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

            var chosen = combo.SelectedItem as Choice;
            bool canAfford = race != null && (decimal)_binding.RaceWealth.GetValue(race) >= Cost;
            button.Enabled = chosen != null && !chosen.IsCurrent && canAfford;
        }

        /// <summary>Rebuilds the dropdown only when the list of valid terrains (or the current terrain) has actually changed, and
        /// never while the user has the list open.</summary>
        private static void RefreshChoices(ComboBox combo, object body)
        {
            if (combo.DroppedDown) return;

            List<Choice> fresh;
            try { fresh = BuildChoices(body); }
            catch (Exception) { return; }          // the game was in the middle of updating the body; try again next tick

            var shown = combo.Items.Cast<Choice>().ToList();
            bool same = shown.Count == fresh.Count;
            for (int i = 0; same && i < fresh.Count; i++)
                same = ReferenceEquals(shown[i].Terrain, fresh[i].Terrain) && shown[i].IsCurrent == fresh[i].IsCurrent;
            if (same) return;

            object keep = (combo.SelectedItem as Choice)?.Terrain;
            combo.Items.Clear();
            int selected = -1;
            for (int i = 0; i < fresh.Count; i++)
            {
                combo.Items.Add(fresh[i]);
                if (ReferenceEquals(fresh[i].Terrain, keep) && !fresh[i].IsCurrent) selected = i;
                if (selected < 0 && fresh[i].IsCurrent) selected = i;
            }
            if (combo.Items.Count > 0) combo.SelectedIndex = Math.Max(0, selected);
            combo.Enabled = combo.Items.Count > 0;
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

            var button = new Button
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
            button.Click += (s, e) => OnApply(form, combo);

            Size textSize = TextRenderer.MeasureText(button.Text, button.Font);
            button.Width = textSize.Width + 18;
            button.Height = Math.Max(Math.Max(combo.Height, textSize.Height + 8), 22);

            host.Controls.Add(label);
            host.Controls.Add(combo);
            host.Controls.Add(button);
            label.BringToFront();
            combo.BringToFront();
            button.BringToFront();

            host.SizeChanged += (s, e) => PositionControls(form, host);
            if (row != host) row.SizeChanged += (s, e) => PositionControls(form, host);

            var tip = new ToolTip();
            tip.SetToolTip(button, "Change this body's terrain to the selected type for " + Cost.ToString("N0") + " wealth. Takes effect immediately.");
            tip.SetToolTip(combo, "The terrain types Aurora considers valid for this body (same base terrain type).");
            Owner.LogInfo("[TerrainModification] Added the terrain controls to the Environment tab.");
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
            if (gasCheck != null && button.ForeColor != gasCheck.ForeColor)
            {
                button.ForeColor = gasCheck.ForeColor;
                button.FlatAppearance.BorderColor = gasCheck.ForeColor;
            }
            if (button.BackColor != row.BackColor) button.BackColor = row.BackColor;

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

                Owner.LogInfo(string.Format("[TerrainModification] {0}: terrain {1} -> {2} for {3:N0} wealth.",
                    _binding.ColonyName.GetValue(colony, null), before, chosen.Name, Cost));

                RefreshWindow(form);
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
