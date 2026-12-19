# Media Player

A standalone WidgetRail sample for Windows x64. Use a development host with
protocol 158. The Native AOT sample needs full trust because it accepts local
file paths. Neither WebView nor a helper process handles playback.

Run `./samples/MediaPlayerWidget/Build.ps1` in PowerShell 7 from the repository
root with the repository's .NET and Native AOT build tools. The script prints
the unsigned package path and leaves installation to the developer. Use an
isolated development catalogue. No signing or release credentials are needed.

Choose **Audio** to load a locally generated melody or **Video** to load the
SDK Gallery clip. Select Play, then pin **Mini player**. Close the overlay to
move the picture into the pin. Return to the widget or enter pin interaction to
move it back and forth. **Stop** retires the track and removes its pin layout.
The sample clips loop. An ordinary local or public file plays once.

The audio view binds its own buttons, labels and sliders to the native player.
The video view styles the host transport with WRSS. The mini player borrows the
same decoder with compact controls. Windows receives the sample title or the
generic name **Media Player** for a local or public file. No file path or
address is published as system metadata.

You can also paste an absolute local path or direct public HTTPS media URL.
The sample rejects links containing credentials, fragments or query parameters.
Use media you have permission to play. A website address is not a media file.
Remote MPD links use the host's existing public DASH policy. The host's codec,
size and network limits apply. Paths are shared with the local host for
playback. The widget saves no media history.

The [SDK contract](../../docs/reference/widget-media-player.md#one-continuous-native-player)
explains the ownership rules. Run `dotnet run --project tests/MediaPlayerWidget.Tests -c Release`
for the offline presentation and input checks.
