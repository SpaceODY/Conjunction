using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using Conjunction.Shared;

namespace Conjunction.Launcher
{
    /// <summary>The expanded row (launcher.md "Server details"): game mode, version, mods and the limits, from the last ping
    /// reply, the fetched modpack and the public listing. Only the selected row is expanded; the chevron folds it.</summary>
    public sealed partial class ServerItem
    {
        private bool _expanded;
        public bool Expanded
        {
            get => _expanded;
            set { if (_expanded == value) return; _expanded = value; Changed(nameof(Expanded)); Changed(nameof(DetailsVisibility)); Changed(nameof(Chevron)); Changed(nameof(DetailLines)); }
        }
        public Visibility DetailsVisibility => _expanded ? Visibility.Visible : Visibility.Collapsed;
        /// <summary>Segoe Fluent: ChevronUp / ChevronDown.</summary>
        public string Chevron => _expanded ? "" : "";

        private ModPack _pack;
        /// <summary>The server's modpack, kept from the row's periodic check (null until fetched).</summary>
        public ModPack Pack { get => _pack; set { _pack = value; Changed(nameof(DetailLines)); } }

        public List<ServerDetails.Line> DetailLines => _expanded ? ServerDetails.Describe(Status, _pack, Listing) : new List<ServerDetails.Line>();

        private bool _official;
        /// <summary>Its identity key is on SpaceODY's signed official list (MainWindow.Official.cs). The key, not the name: joining pins it.</summary>
        public bool Official
        {
            get => _official;
            set { if (_official == value) return; _official = value; Changed(nameof(Official)); Changed(nameof(OfficialVisibility)); }
        }
        public Visibility OfficialVisibility => _official ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>Details are laid out two to a line (WrapPanel): each cell takes half the width, less its right margin.</summary>
    public sealed class HalfWidth : System.Windows.Data.IValueConverter
    {
        public static readonly HalfWidth Instance = new HalfWidth();
        public object Convert(object value, Type t, object p, CultureInfo c) => value is double w && w > 40 ? Math.Floor(w / 2) - 19 : 200.0;
        public object ConvertBack(object value, Type t, object p, CultureInfo c) => throw new NotSupportedException();
    }
}
