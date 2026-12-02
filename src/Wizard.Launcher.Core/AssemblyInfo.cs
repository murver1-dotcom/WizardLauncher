// layer: backend | responsibility: assembly attributes — windows platform support and InternalsVisibleTo grants
using System.Runtime.CompilerServices;
using System.Runtime.Versioning;

[assembly: SupportedOSPlatform("windows")]
[assembly: InternalsVisibleTo("Wizard.Launcher.Tests")]
[assembly: InternalsVisibleTo("Wizard.Launcher.App")]
[assembly: InternalsVisibleTo("WizardLauncher")]
