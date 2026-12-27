# ReTrak for Emby

ReTrak for Emby is a plugin for Emby Server that automatically scrobbles media playback progress to your ReTrak profile, imports watched states from it, and adds what is in your library to your ReTrak collection.

## Features

- **Real-Time Scrobbles**: Automatically reports play, pause, resume, and stop events from any Emby client to ReTrak.
- **Watched State Import**: Imports watched states and playback progress from ReTrak into Emby. ReTrak has no endpoint for bulk watched updates, so Emby reports plays through scrobbling only.
- **Automatic Collection Updates**: Adds movies and episodes to your ReTrak collection as they are added to your Emby libraries, and through the **Add libraries to ReTrak collections** scheduled task. This never removes anything. Each user can opt in or out.
- **Collection Sync on Demand**: Each user can make their ReTrak collection match their Emby libraries, which also removes what is not in Emby. This happens only when they confirm it, never on a schedule. See [Sync your collection](#5-sync-your-collection).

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

### 5. Sync Your Collection

There are two ways to sync your collection, both on the same page:

| | Adds what is missing | Removes what is not in Emby | When |
| --- | --- | --- | --- |
| **Sync collection** checkbox | Yes | Never | When something is added to Emby, and when the **Add libraries to ReTrak collections** task runs |
| **Compare with ReTrak**, then **Sync now** | Yes | Yes | Once, each time you confirm it |

The checkbox is on for new users. Uncheck it to opt out. While it is on, something you remove from your collection on ReTrak comes back the next time the scheduled task runs, if it is still in Emby.

The scheduled task has no schedule of its own: an administrator sets one, or starts it, under **Scheduled Tasks**.

**Compare with ReTrak** shows what a sync would add and remove. Nothing changes until you select **Sync now**.

- **Removing is permanent.** Items you added to ReTrak some other way are removed too if they are not in Emby. Their watch history stays.
- **Physical copies are safe.** To keep a movie, season, or show you own on disc or tape, open it on ReTrak and add a physical copy. A copy of a season or show covers all its episodes.
- **Only what you can see counts.** Items in libraries you have no access to count as missing from Emby. Items in excluded folders are neither added nor removed.
- **When in doubt, it stays.** Items are matched by id first, then by episode number, or by title and year. Movies and episodes that Emby may have, without the ids to tell, are not removed.
- **Give Emby TMDB ids for the best result.** ReTrak knows every movie, show, and episode by its TMDB id. Without one, a movie or show with another title than on ReTrak can't be recognized, and episodes in another order, such as DVD order, are matched to the wrong ones. The preview warns about both, so check its list.
- **Nothing is removed when Emby lists no movies or no episodes** for that kind, as the library is then more likely offline than empty. A drive that is only partly available can still make items look missing, so check the list.
- Removing needs a ReTrak server that supports physical copies. With an older one, the sync only adds.
