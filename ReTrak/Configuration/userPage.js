define([
  "loading",
  "emby-input",
  "emby-button",
  "emby-checkbox",
], function (loading) {
  "use strict";

  // Only covers the signed-in user, unlike the plugin configuration, which is limited to administrators
  function settingsUrl() {
    return ApiClient.getUrl("ReTrak/Settings");
  }

  function loadSettings(form) {
    loading.show();
    ApiClient.getJSON(settingsUrl()).then(function (settings) {
      var elements = form.elements;
      elements.txtUserAccessToken.value = settings.AccessToken || "";
      elements.chkUserSkipUnwatchedImportFromReTrak.checked = settings.SkipUnwatchedImportFromReTrak;
      elements.chkUserSyncCollection.checked = settings.SyncCollection;
      elements.chkUserExtraLogging.checked = settings.ExtraLogging;
      elements.chkUserExportMediaInfo.checked = settings.ExportMediaInfo;
      loading.hide();
    }).catch(function (err) {
      console.error("Error loading ReTrak settings:", err);
      loading.hide();
      Dashboard.alert("Your ReTrak settings could not be loaded.");
    });
  }

  function onSubmit(ev) {
    ev.preventDefault();
    loading.show();

    var elements = ev.currentTarget.elements;
    ApiClient.ajax({
      type: "POST",
      url: settingsUrl(),
      contentType: "application/json",
      data: JSON.stringify({
        AccessToken: elements.txtUserAccessToken.value,
        SkipUnwatchedImportFromReTrak: elements.chkUserSkipUnwatchedImportFromReTrak.checked,
        SyncCollection: elements.chkUserSyncCollection.checked,
        ExtraLogging: elements.chkUserExtraLogging.checked,
        ExportMediaInfo: elements.chkUserExportMediaInfo.checked,
      }),
    }).then(function () {
      loading.hide();
      Dashboard.alert("Settings saved.");
    }).catch(function (err) {
      console.error("Error saving ReTrak settings:", err);
      loading.hide();
      Dashboard.alert("Your ReTrak settings could not be saved. Check the API key.");
    });

    return false;
  }

  // COLLECTION SYNC

  var pollMs = 2000;

  function count(number, noun) {
    return number + " " + noun + (number === 1 ? "" : "s");
  }

  function describeStatus(status) {
    switch (status.State) {
      case "Comparing":
        return "Comparing your libraries with ReTrak. This can take a few minutes.";
      case "Syncing":
        return "Syncing. You can leave this page, the sync goes on.";
      case "Done":
        return "Done. Added " + count(status.Added, "item") + " and removed " + count(status.Removed, "item") + "." +
          (status.NotFound ? " ReTrak does not know " + count(status.NotFound, "item") + ", which the Emby server log lists." : "");
      case "Failed":
        return "That did not work. " + ((status.Notes || []).join(" ") ||
          "Compare again to see what is left to do. The Emby server log has the details.");
      case "Ready":
        if (!hasChanges(status)) {
          return (status.Notes || []).length ? "Nothing to change." : "Your collection already matches your libraries.";
        }
        return "Add " + count(status.MoviesToAdd, "movie") + " and " + count(status.EpisodesToAdd, "episode") +
          (status.MoviesToUpdate ? ". Update the media info of " + count(status.MoviesToUpdate, "movie") : "") +
          ". Remove " + count(status.MoviesToRemove, "movie") + " and " + count(status.EpisodesToRemove, "episode") + ".";
      default:
        return "";
    }
  }

  function hasChanges(status) {
    return status.MoviesToAdd + status.MoviesToUpdate + status.EpisodesToAdd + (status.Removals || []).length > 0;
  }

  // Titles come from ReTrak, so they are only ever set as text
  function fillList(list, lines) {
    list.textContent = "";
    lines.forEach(function (line) {
      var item = document.createElement("li");
      item.textContent = line;
      list.appendChild(item);
    });
  }

  function initCollectionSync(view) {
    var compareButton = view.querySelector("#btnCompareCollection");
    var runButton = view.querySelector("#btnRunCollectionSync");
    var statusText = view.querySelector("#collectionSyncStatus");
    var preview = view.querySelector("#collectionSyncPreview");
    var notes = view.querySelector("#collectionSyncNotes");
    var removals = view.querySelector("#collectionSyncRemovals");
    var current = null;
    var timer = null;
    // Raised whenever an earlier answer must no longer be shown
    var turn = 0;

    function show(status) {
      current = status;
      var isRunning = status.State === "Comparing" || status.State === "Syncing";
      var isReady = status.State === "Ready";
      var removed = status.Removals || [];

      compareButton.disabled = isRunning;
      runButton.disabled = !isReady;
      statusText.textContent = describeStatus(status);
      preview.classList.toggle("hide", !isReady);
      runButton.classList.toggle("hide", !hasChanges(status));
      fillList(notes, status.Notes || []);
      removals.classList.toggle("hide", !removed.length);
      removals.open = removed.length > 0;
      fillList(removals.querySelector("ul"), removed);

      clearTimeout(timer);
      if (isRunning) {
        timer = setTimeout(refresh, pollMs);
      }
    }

    function request(promise, failed) {
      var mine = ++turn;
      clearTimeout(timer);
      return promise.then(function (status) {
        if (mine === turn) {
          show(status);
        }
      }).catch(function (err) {
        console.error("Error syncing the ReTrak collection:", err);
        if (mine === turn) {
          failed();
        }
      });
    }

    function refresh() {
      return request(ApiClient.getJSON(ApiClient.getUrl("ReTrak/CollectionSync")), function () {
        // The server may be busy or restarting
        timer = setTimeout(refresh, pollMs * 5);
      });
    }

    function post(path, body, message) {
      compareButton.disabled = true;
      runButton.disabled = true;
      return request(ApiClient.ajax({
        type: "POST",
        url: ApiClient.getUrl("ReTrak/CollectionSync/" + path),
        contentType: "application/json",
        data: JSON.stringify(body),
        dataType: "json",
      }), function () {
        compareButton.disabled = false;
        preview.classList.add("hide");
        statusText.textContent = message;
      });
    }

    compareButton.addEventListener("click", function () {
      post("Compare", {}, "The comparison could not start. Save your ReTrak API key first, then try again.");
    });

    runButton.addEventListener("click", function () {
      post("Run", { Id: current.Id }, "The sync could not start. The comparison may be out of date, so compare again.");
    });

    view.addEventListener("viewshow", refresh);
    view.addEventListener("viewhide", function () {
      turn++;
      clearTimeout(timer);
    });
  }

  return function init(view) {
    var form = view.querySelector("#retrakUserConfigurationForm");
    form.addEventListener("submit", onSubmit);
    view.addEventListener("viewshow", function () {
      loadSettings(form);
    });
    initCollectionSync(view);
  };
});
