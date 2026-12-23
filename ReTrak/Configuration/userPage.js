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

  return function init(view) {
    var form = view.querySelector("#retrakUserConfigurationForm");
    form.addEventListener("submit", onSubmit);
    view.addEventListener("viewshow", function () {
      loadSettings(form);
    });
  };
});
