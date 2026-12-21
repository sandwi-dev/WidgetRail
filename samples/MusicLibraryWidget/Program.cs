using WidgetRail.Samples.MusicLibrary;
using WidgetRail.WidgetRuntime;

return await WidgetApplicationBootstrap.RunAsync(args, services => new MusicLibraryWidget(torBox: TorBoxProvider.Create(services)));
