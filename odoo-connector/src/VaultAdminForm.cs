// Vault administration - what VaultAdmin was in SolidWorks Workgroup PDM: where the vault is, its projects, its users
// and groups, and what each of them may do in each project. The rules are in solidworks/addin/src/VaultAdmin.cs
// (shared with the SolidWorks add-in); this is only the window.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using LaserCAM.SolidWorks;

namespace LaserCAM.OdooConnector
{
    public class VaultAdminForm : Form
    {
        readonly TabControl _tabs = new TabControl { Dock = DockStyle.Fill };
        readonly Label _banner = new Label { Dock = DockStyle.Top, Height = 40, Padding = new Padding(10, 6, 10, 0) };
        // the vault
        readonly Label _where = new Label { AutoSize = true, Margin = new Padding(3, 6, 3, 6) };
        readonly TextBox _name = new TextBox { Width = 260 };
        readonly Button _rename = new Button { Text = "Save the name", AutoSize = true };
        readonly Button _folders = new Button { Text = "Vault folder and working folder...", AutoSize = true };
        // projects
        readonly TreeView _projects = new TreeView { Dock = DockStyle.Fill, HideSelection = false, ImageList = VaultUi.Icons };
        // users and groups
        readonly ListView _users = new ListView { View = View.Details, FullRowSelect = true, Dock = DockStyle.Fill, HideSelection = false, MultiSelect = false };
        readonly ListBox _groups = new ListBox { Dock = DockStyle.Fill, IntegralHeight = false };
        // access
        readonly TreeView _accessTree = new TreeView { Dock = DockStyle.Fill, HideSelection = false, ImageList = VaultUi.Icons };
        readonly ListView _access = new ListView { View = View.Details, FullRowSelect = true, Dock = DockStyle.Fill, HideSelection = false, MultiSelect = false, ShowItemToolTips = true };
        readonly List<Control> _adminOnly = new List<Control>();
        // projects are also made and changed by a project manager ("manage" on a project); the vault itself says no when it may not be done
        readonly List<Control> _needVault = new List<Control>();
        VaultRef _vault;
        bool _admin;
        static string Me { get { return Environment.UserName; } }

        readonly string _fixedDir;

        /// <param name="vaultDir">a vault other than the one in the settings (the window check uses a copy); null = the settings</param>
        public VaultAdminForm(string vaultDir = null)
        {
            _fixedDir = vaultDir;
            Text = "Vault administration";
            Width = 880; Height = 600;
            MinimumSize = new Size(640, 420);
            StartPosition = FormStartPosition.CenterParent;
            WindowPlace.Remember(this, "vault-admin");   // it opens where it was left
            Font = SystemFonts.MessageBoxFont;
            if (Branding.AppIcon != null) Icon = Branding.AppIcon;
            _tabs.TabPages.Add(VaultTab());
            _tabs.TabPages.Add(ProjectsTab());
            _tabs.TabPages.Add(UsersTab());
            _tabs.TabPages.Add(AccessTab());
            Controls.Add(_tabs); Controls.Add(_banner);
            Reload();
        }

        // ---------------- building the tabs ----------------
        Button Cmd(string text, Action click, bool adminOnly = true)
        {
            var b = new Button { Text = text, AutoSize = true, Margin = new Padding(3, 3, 3, 6) };
            b.Click += (o, e) => Try(click);
            if (adminOnly) _adminOnly.Add(b); else _needVault.Add(b);
            return b;
        }
        static FlowLayoutPanel Side(params Control[] controls)
        {
            var p = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, Dock = DockStyle.Right, Width = 200, WrapContents = false, Padding = new Padding(8, 4, 4, 4) };
            foreach (var c in controls) { c.Width = 180; var b = c as Button; if (b != null) b.AutoSize = false; if (b != null) b.Height = 28; p.Controls.Add(c); }
            return p;
        }

        TabPage VaultTab()
        {
            var page = new TabPage("Vault") { Padding = new Padding(12) };
            var flow = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, Dock = DockStyle.Fill, WrapContents = false, AutoScroll = true };
            _folders.Click += (o, e) => { if (VaultUi.EditFolders(this)) Reload(); };
            _rename.Click += (o, e) => Try(() => Vault.SetName(_vault, Me, _name.Text));
            _adminOnly.Add(_rename); _adminOnly.Add(_name);
            var nameRow = new FlowLayoutPanel { AutoSize = true, Margin = new Padding(0, 10, 0, 0) };
            nameRow.Controls.Add(new Label { Text = "Name of the vault:", AutoSize = true, Margin = new Padding(3, 7, 6, 3) });
            nameRow.Controls.Add(_name); nameRow.Controls.Add(_rename);
            flow.Controls.Add(_where);
            flow.Controls.Add(_folders);
            flow.Controls.Add(nameRow);
            flow.Controls.Add(new Label
            {
                AutoSize = true, MaximumSize = new Size(780, 0), ForeColor = SystemColors.GrayText, Margin = new Padding(3, 18, 3, 3),
                Text = "How it works. The vault is a folder (usually on a network drive) that holds every document with all its revisions. "
                     + "A person opens a document as a copy in their own working folder, takes ownership to change it, and checks it in as the next revision.\n\n"
                     + "A person is known by the Windows user name. Until the first user is added here, everyone who can reach the folder administers the vault. "
                     + "After that an administrator may do everything; for the others each project says nothing, read, write or manage - for the person, for a group, or for everyone. "
                     + "A project that says nothing follows the project above it; when nothing is said anywhere, a user may read. A person who is not a user sees nothing.\n\n"
                     + "Read: sees and opens. Write: also takes ownership, checks in, adds documents and moves them between projects. "
                     + "Manage (a project manager): also makes, renames, moves and deletes the projects inside that project; manage on the whole vault covers the top projects. "
                     + "Users, groups and access are set only by an administrator.\n\n"
                     + "These rules are kept by the programs. Whoever can write to the folder with Windows Explorer can still change it: "
                     + "for real protection also set the Windows rights of the folder.",
            });
            page.Controls.Add(flow);
            return page;
        }

        TabPage ProjectsTab()
        {
            var page = new TabPage("Projects") { Padding = new Padding(8) };
            var side = Side(
                Cmd("New project...", () => NewProject(false), false),
                Cmd("New project inside...", () => NewProject(true), false),
                Cmd("Rename...", RenameProject, false),
                Cmd("Move...", MoveProject, false),
                Cmd("Delete", DeleteProject, false));
            page.Controls.Add(_projects); page.Controls.Add(side);
            return page;
        }

        TabPage UsersTab()
        {
            var page = new TabPage("Users and groups") { Padding = new Padding(8) };
            _users.Columns.Add("Windows user name", 150); _users.Columns.Add("Full name", 150); _users.Columns.Add("Administrator", 90); _users.Columns.Add("Groups", 220);
            _users.DoubleClick += (o, e) => { if (_admin) Try(() => EditUser(false)); };
            var split = new SplitContainer { Dock = DockStyle.Fill, Orientation = Orientation.Horizontal, SplitterDistance = 260 };
            var userSide = Side(Cmd("Add user...", () => EditUser(true)), Cmd("Change...", () => EditUser(false)), Cmd("Remove", RemoveUser));
            split.Panel1.Controls.Add(_users); split.Panel1.Controls.Add(userSide);
            var groupSide = Side(Cmd("Add group...", AddGroup), Cmd("Remove group", RemoveGroup));
            var groupHead = new Label { Text = "Groups (a way to give the same access to several people at once)", Dock = DockStyle.Top, Height = 22 };
            split.Panel2.Controls.Add(_groups); split.Panel2.Controls.Add(groupSide); split.Panel2.Controls.Add(groupHead);
            page.Controls.Add(split);
            return page;
        }

        TabPage AccessTab()
        {
            var page = new TabPage("Access") { Padding = new Padding(8) };
            _access.Columns.Add("Who", 170); _access.Columns.Add("Set here", 70); _access.Columns.Add("Comes to", 420);
            _accessTree.AfterSelect += (o, e) => FillAccess();
            var side = Side(
                Cmd("Manage", () => SetAccess("manage")),
                Cmd("Write", () => SetAccess("write")),
                Cmd("Read", () => SetAccess("read")),
                Cmd("None", () => SetAccess("none")),
                Cmd("Not set here", () => SetAccess("")));
            side.Width = 130;
            foreach (Control c in side.Controls) c.Width = 110;
            // the projects on the left at a fixed width (it can be dragged), the list takes the rest
            _accessTree.Dock = DockStyle.Left;
            _accessTree.Width = 250;
            page.Controls.Add(_access); page.Controls.Add(side); page.Controls.Add(new Splitter { Dock = DockStyle.Left, Width = 5 }); page.Controls.Add(_accessTree);
            return page;
        }

        // ---------------- reading the vault ----------------
        void Try(Action action)
        {
            try { action(); }
            catch (VaultException ex) { MessageBox.Show(this, ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning); }
            catch (Exception ex) { MessageBox.Show(this, "That did not work: " + ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Error); }
            Reload();
        }

        void Reload()
        {
            var s = Settings.Load();
            string dir = (_fixedDir ?? s.PDM_VAULT ?? "").Trim();
            string work = (s.PDM_WORKDIR ?? "").Trim() == "" ? VaultUi.DefaultWorkDir : s.PDM_WORKDIR.Trim();
            string problem = "";
            _vault = null;
            try { if (dir != "") _vault = Vault.Open(dir); } catch (VaultException ex) { problem = ex.Message; }
            _admin = _vault != null && Vault.IsAdmin(_vault, Me);
            _where.Text = "Vault folder:      " + (dir == "" ? "(not set)" : dir) + "\nWorking folder:  " + work + "\nYou:                    " + Me;
            _name.Text = _vault == null ? "" : Vault.S(_vault.Index, "name");
            bool open = _vault != null && Vault.Users(_vault).Count == 0;
            bool manages = _vault != null && (Vault.CanManageIn(_vault, Me, "") || Vault.Projects(_vault).Any(p => Vault.CanManageIn(_vault, Me, p)));
            foreach (var c in _needVault) c.Enabled = _vault != null && (_admin || manages);
            _banner.ForeColor = _vault == null || (!_admin && !manages) ? Color.Firebrick : open ? Color.DarkGoldenrod : SystemColors.ControlText;
            _banner.Text = _vault == null ? (dir == "" ? "No vault folder is set. Open the Vault tab and choose the folder." : "The vault cannot be opened: " + problem)
                : !_admin && manages ? "You (" + Me + ") manage projects in this vault: you make and change projects where you manage. Users and access are set by an administrator."
                : !_admin ? "You (" + Me + ") are not an administrator of this vault: you can look, not change."
                : open ? "No users are set up yet, so everyone who reaches the folder administers this vault. Add yourself as the first user (Users and groups)."
                : "You administer this vault.";
            foreach (var c in _adminOnly) c.Enabled = _admin;
            FillProjects();
            FillUsers();
            FillAccessTree();
        }

        static string Picked(TreeView tree) { var t = tree.SelectedNode == null ? null : tree.SelectedNode.Tag as string; return t == null ? null : t.Substring(2); }
        static void Keep(TreeView tree, string path)
        {
            if (path == null) return;
            foreach (var n in All(tree.Nodes)) if (string.Equals((n.Tag as string ?? "  ").Substring(2), path, StringComparison.OrdinalIgnoreCase)) { tree.SelectedNode = n; return; }
        }
        static IEnumerable<TreeNode> All(TreeNodeCollection nodes)
        {
            foreach (TreeNode n in nodes) { yield return n; foreach (var d in All(n.Nodes)) yield return d; }
        }

        void FillProjects()
        {
            string picked = Picked(_projects);
            _projects.BeginUpdate();
            _projects.Nodes.Clear();
            if (_vault != null)
            {
                var made = new Dictionary<string, TreeNode>(StringComparer.OrdinalIgnoreCase);
                VaultUi.FillProjects(_projects.Nodes, Vault.Projects(_vault), made);
                var counts = _vault.Items.Values.GroupBy(v => Vault.S(Vault.D(v), "project"), StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.Count(), StringComparer.OrdinalIgnoreCase);
                foreach (var kv in made) { int n; if (counts.TryGetValue(kv.Key, out n)) kv.Value.Text += "   (" + n + ")"; }
                int loose;
                if (counts.TryGetValue("", out loose)) _projects.Nodes.Add(new TreeNode(VaultUi.NoProject + "   (" + loose + ")") { ForeColor = SystemColors.GrayText, ImageKey = "none", SelectedImageKey = "none" });
                _projects.ExpandAll();
            }
            _projects.EndUpdate();
            Keep(_projects, picked);
        }

        void FillUsers()
        {
            string picked = _users.SelectedItems.Count > 0 ? _users.SelectedItems[0].Text : null;
            object group = _groups.SelectedItem;
            _users.Items.Clear();
            _groups.Items.Clear();
            if (_vault == null) return;
            foreach (var u in Vault.Users(_vault))
            {
                var row = new ListViewItem(new[] { u.Name, u.FullName, u.Admin ? "yes" : "", string.Join(", ", u.Groups) }) { Tag = u };
                _users.Items.Add(row);
                if (u.Name == picked) row.Selected = true;
            }
            foreach (var g in Vault.Groups(_vault)) _groups.Items.Add(g);
            if (group != null && _groups.Items.Contains(group)) _groups.SelectedItem = group;
        }

        void FillAccessTree()
        {
            string picked = Picked(_accessTree) ?? "";
            _accessTree.BeginUpdate();
            _accessTree.Nodes.Clear();
            if (_vault != null)
            {
                var root = new TreeNode("(the whole vault)") { Tag = "p:", ImageKey = "vault", SelectedImageKey = "vault" };
                _accessTree.Nodes.Add(root);
                VaultUi.FillProjects(root.Nodes, Vault.Projects(_vault), new Dictionary<string, TreeNode>(StringComparer.OrdinalIgnoreCase));
                _accessTree.ExpandAll();
                _accessTree.SelectedNode = root;
            }
            _accessTree.EndUpdate();
            Keep(_accessTree, picked);
            FillAccess();
        }

        void FillAccess()
        {
            string picked = _access.SelectedItems.Count > 0 ? _access.SelectedItems[0].Tag as string : null;
            _access.Items.Clear();
            string project = Picked(_accessTree);
            if (_vault == null || project == null) return;
            var here = Vault.AccessEntries(_vault, project);
            Action<string, string, string> add = (who, key, result) =>
            {
                string set;
                var row = new ListViewItem(new[] { who, here.TryGetValue(key, out set) ? set : "-", result }) { Tag = key, ToolTipText = result };
                _access.Items.Add(row);
                if (key == picked) row.Selected = true;
            };
            add("Everyone (every user)", "*", "");
            foreach (var g in Vault.Groups(_vault)) add("Group: " + g, "g:" + g, "");
            foreach (var u in Vault.Users(_vault))
            {
                var a = Vault.AccessOf(_vault, u.Name, project);
                add(u.Name + (u.FullName == "" ? "" : "  (" + u.FullName + ")"), "u:" + u.Name.ToLowerInvariant(), a.Level + "  -  " + a.Why);
            }
        }

        // ---------------- commands ----------------
        void NewProject(bool inside)
        {
            string parent = inside ? Picked(_projects) : "";
            if (inside && string.IsNullOrEmpty(parent)) throw new VaultException("Pick the project the new one goes into.");
            string name = VaultUi.Ask(this, "New project", inside ? "Name of the new project inside " + parent + ":" : "Name of the new project:");
            if (string.IsNullOrEmpty(name)) return;
            if (name.Contains("/") || name.Contains("\\")) throw new VaultException("A project name cannot contain / or \\.");
            Vault.AddProject(_vault, Me, parent == "" ? name : parent + "/" + name);
        }
        string PickedProject()
        {
            string p = Picked(_projects);
            if (string.IsNullOrEmpty(p)) throw new VaultException("Pick a project first.");
            return p;
        }
        void RenameProject()
        {
            string p = PickedProject();
            string name = VaultUi.Ask(this, "Rename project", "New name of " + p + ":", Vault.LeafProject(p));
            if (string.IsNullOrEmpty(name) || name == Vault.LeafProject(p)) return;
            if (name.Contains("/") || name.Contains("\\")) throw new VaultException("A project name cannot contain / or \\.");
            string parent = Vault.ParentProject(p);
            Vault.RenameProject(_vault, Me, p, parent == "" ? name : parent + "/" + name);
        }
        void MoveProject()
        {
            string p = PickedProject();
            string to = VaultUi.PickProject(this, "Move " + p + " into", Vault.Projects(_vault).Where(x => !x.Equals(p, StringComparison.OrdinalIgnoreCase) && !x.StartsWith(p + "/", StringComparison.OrdinalIgnoreCase)), Vault.ParentProject(p));
            if (to == null || to.Equals(Vault.ParentProject(p), StringComparison.OrdinalIgnoreCase)) return;
            Vault.RenameProject(_vault, Me, p, to == "" ? Vault.LeafProject(p) : to + "/" + Vault.LeafProject(p));
        }
        void DeleteProject()
        {
            string p = PickedProject();
            if (MessageBox.Show(this, "Delete the project " + p + "?", Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            Vault.DeleteProject(_vault, Me, p);
        }

        void EditUser(bool isNew)
        {
            VaultUser user = isNew ? new VaultUser { Name = Vault.Users(_vault).Count == 0 ? Me : "", Admin = Vault.Users(_vault).Count == 0 }
                : _users.SelectedItems.Count > 0 ? (VaultUser)_users.SelectedItems[0].Tag : null;
            if (user == null) throw new VaultException("Pick a user first.");
            using (var f = new Form { Text = isNew ? "Add user" : "Change user", StartPosition = FormStartPosition.CenterParent, FormBorderStyle = FormBorderStyle.FixedDialog, MinimizeBox = false, MaximizeBox = false, ShowInTaskbar = false, Font = Font, ClientSize = new Size(420, 330) })
            {
                var name = new TextBox { Text = user.Name, Left = 150, Top = 14, Width = 250, Enabled = isNew };
                var full = new TextBox { Text = user.FullName, Left = 150, Top = 46, Width = 250 };
                var admin = new CheckBox { Text = "Administrator of the vault", Left = 150, Top = 78, AutoSize = true, Checked = user.Admin };
                var groups = new CheckedListBox { Left = 150, Top = 110, Width = 250, Height = 150, CheckOnClick = true };
                foreach (var g in Vault.Groups(_vault)) groups.Items.Add(g, user.Groups.Contains(g, StringComparer.OrdinalIgnoreCase));
                var ok = new Button { Text = "Save", DialogResult = DialogResult.OK, Left = 214, Top = 286, Width = 90 };
                var cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, Left = 310, Top = 286, Width = 90 };
                f.Controls.AddRange(new Control[] {
                    new Label { Text = "Windows user name:", Left = 14, Top = 17, AutoSize = true }, name,
                    new Label { Text = "Full name:", Left = 14, Top = 49, AutoSize = true }, full, admin,
                    new Label { Text = "Groups:", Left = 14, Top = 112, AutoSize = true }, groups, ok, cancel });
                f.AcceptButton = ok; f.CancelButton = cancel;
                if (f.ShowDialog(this) != DialogResult.OK) return;
                Vault.SetUser(_vault, Me, new VaultUser { Name = name.Text.Trim(), FullName = full.Text.Trim(), Admin = admin.Checked, Groups = groups.CheckedItems.Cast<string>().ToList() });
            }
        }
        void RemoveUser()
        {
            if (_users.SelectedItems.Count == 0) throw new VaultException("Pick a user first.");
            string name = _users.SelectedItems[0].Text;
            if (MessageBox.Show(this, "Remove " + name + " from the users of the vault?\nWhat that person owns stays owned until an administrator releases it.", Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            Vault.RemoveUser(_vault, Me, name);
        }
        void AddGroup()
        {
            string name = VaultUi.Ask(this, "Add group", "Name of the group:");
            if (!string.IsNullOrEmpty(name)) Vault.AddGroup(_vault, Me, name);
        }
        void RemoveGroup()
        {
            if (_groups.SelectedItem == null) throw new VaultException("Pick a group first.");
            if (MessageBox.Show(this, "Remove the group " + _groups.SelectedItem + "?\nIts members stay users; what was set for the group is removed.", Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            Vault.RemoveGroup(_vault, Me, (string)_groups.SelectedItem);
        }
        void SetAccess(string level)
        {
            string project = Picked(_accessTree);
            if (project == null || _access.SelectedItems.Count == 0) throw new VaultException("Pick a project on the left and a row on the right first.");
            Vault.SetAccess(_vault, Me, project, (string)_access.SelectedItems[0].Tag, level);
        }
    }
}
