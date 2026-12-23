# ReTrak for Emby

ReTrak for Emby is a plugin for Emby Server that automatically scrobbles media playback progress to your ReTrak profile, imports watched states from it, and keeps your ReTrak collection in sync.

## Features

- **Real-Time Scrobbles**: Automatically reports play, pause, resume, and stop events from any Emby client to ReTrak.
- **Watched State Import**: Imports watched states and playback progress from ReTrak into Emby. ReTrak has no endpoint for bulk watched updates, so Emby reports plays through scrobbling only.
- **Collection Sync**: Syncs your local digital or physical library to your ReTrak collection. Emby reports a deleted show, season, or folder as a single item, so run the **Sync library to retrak.tv** scheduled task to remove everything that was in it. Movies or episodes are left alone while the library has none at all, in case it is only unavailable.

> [!WARNING]
> The **Sync library to retrak.tv** task removes movies and episodes from a user's ReTrak collection that are not in the Emby libraries they can access, are in an excluded folder, or have no IMDb, TMDB, or TVDB id in Emby, including any added to ReTrak some other way. To keep them, turn off **Sync collection** for that user before running the task, and leave it off.

## Setup Guide

### 1. Get the Plugin

**Option A: Download the release (recommended)**

Download `retrak-emby.dll` from the [latest release](https://github.com/redeuxx/retrak-emby/releases/latest). No compilation required.

**Option B: Build from source**

To compile the plugin yourself, install the .NET 10 SDK, then use the dotnet CLI or build with Visual Studio:
```bash
dotnet build ReTrak.sln -c Release
```
This produces a `retrak-emby.dll` file in the build output directory (`ReTrak/bin/Release/netstandard2.0/`). Run the tests with `dotnet test ReTrak.sln`.

### 2. Install the Plugin
1. Copy the `retrak-emby.dll` file.
2. Paste it into the `plugins` folder inside your Emby Server data directory.
3. Restart your Emby Server to load the plugin.

### 3. Configuration
1. Open the Emby Server Dashboard.
2. Navigate to **Plugins** in the left sidebar and select the **ReTrak** plugin.
3. Enter your ReTrak server URL (defaults to `https://retrak.tv`).
4. Select an Emby user, enter their ReTrak API key, and click **Save**.

### 4. Per-User Configuration (Non-Admin Settings)

Users can enter their own ReTrak API key and sync options, without administrator rights: open the settings in the Emby web app and select **ReTrak** under their preferences.

On Emby versions before 4.8 the page is not listed there. Users can open it directly instead (replace `<your-emby-server>` with your actual server domain or IP address):

```text
http://<your-emby-server>/web/index.html#!/configurationpage?name=retrakuser
```
