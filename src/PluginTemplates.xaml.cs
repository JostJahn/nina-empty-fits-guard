using System.ComponentModel.Composition;
using System.Windows;

namespace NinaEmptyFits;

[Export(typeof(ResourceDictionary))]
public partial class PluginTemplates : ResourceDictionary {
    public PluginTemplates() => InitializeComponent();
}
