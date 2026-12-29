# Rolling Vine Stats

With the rolling 180 day Vine window, it occurs to me that this can catch you by surprise.  For example if you have requested 100 items, and reviewed 90 of them you have a 90% review rate.  Over the course of 5 days 7 of those reviewed items roll off.  Now you have 83 reviewed items out of 95 items, which is 89.2%.  At this point it's unclear if there is any grace period, or if this immediately drops you down to silver.  I'd rather avoid the situation at all by knowing what my stats could look like in the future.

My coding skills are weak, so AI did all the real work here.  I designed this around what I wanted and as the sole target audience, it met my needs.  I was talking about the upcoming changes to a friend that used to be in Vine and the app and he thought I should share it, so it was changed and many items that were hard coded are now options that can be configured for someone's own preferences.  Remember, AI can make mistakes, and I can make even more, so the code is there for you to review.  Use it as it exists, fork and modify it, or take the concepts and implement them in your own way and create a totally new app.

Why an app instead of a browser extension that you don't have to actually launch and would work on Mac and Linux as well?  See above paragraph, an extension is completely outside my area of knowledge and I'm for sure not going through the process to actually publish an extension to a webstore.

This is a Windows app for Amazon Vine Voices that facilitates submitting Vine reviews, saving copies locally and keeps track of your **rolling 180-day Vine statistics**: how many items you've requested, how many you've reviewed, and where your review rate stands against the Silver and Gold tier minimums. It also allows you to see what your stats would be based upon a configurable number of days items to roll out of the 180 day window.

![Rolling Vine Stats dashboard (sample data)](docs/dashboard.png)

> Not affiliated with, endorsed by, or connected to Amazon. "Amazon" and "Vine" are trademarks of Amazon.com, Inc. Use at your own risk.

## Features

- **Dashboard:** current review rate and item counts for the last 180 days, counted by order date with cancelled orders removed. Each stat is colored by how close you are to the tier minimum.  All dashboard stats update when the app is opened, or if left open it updates with any change such as reviewing an item, marking an item reviewed or a new import of your Amazon Vine data file.  It also updates when the time crosses midnight or if the PC has come back from being asleep.  On the settings page you can configure the thresholds based upon your own comfort level for when the indicators color green / yellow / red.  These numbers are calculated by the app based on the export from Amazon Vine and reviews created through the app.  Any review not created through the app is not counted unless you go into the Items and Reviews section of the app and manually mark the item as reviewed.  *Note*  The Amazon Vine rolling window is supposed to start 1/6/2027, so if you look at your account page right now the stats in the app will not match what you see since the Vine page is still showing the set 6 month review window between evaluations.  
- **Roll-off projection:** what your numbers will look like after the orders in the next *n* days drop out of the window and shows the products for that time frame and the date they will roll off.  It is possible for your stats to be fine based upon the timeframe you select for your projection, but that at a point inside that window where you would fall below your configured threshold and then back up.  If this occurs, it will note this as a warning.
  - Regardless of the time frame you select or what your prefernces are for showing a stat as green/yellow/red an automatic safety check runs in the background and will show a warning if items requested, or review percentages would fall below Amazon's requirements.  The only time you will see this section is if it applies, otherwise it is not seen.
- **Items & Reviews:** every Vine order that is on the Amazon export and every review that you have written through the app.  Saved reviews not yet submitted show here.  You can mark any item as reviewed that was completed outside the app.  This is necessary for accurate projections.  The app does not gather reviews that you have previously written or wrote outside of the app - I fear that could be looked down upon as potential web-scraping and not something I want to risk for myself, much less for anyone else.
- **Write a review:** a built-in Amazon browser with a review editor, star picker, spell check.  Takes you to the listing of pending reviews from the Amazon Vine page.  Clicking a product link or the Review Item button will open the Amazon review page and activate the form in the app to write a review.  It also opens the product listing in the next tab so you can easily refer to it as necessary.  You can save a review locally as a draft if not complete and come back to it later.  A draft doesn't count as reviewed until you use Save & Fill or mark it as reviewed.  Once happy with your review the Save & Fill button fills out the Amazon review form.  If you are happy with the review, submit the review using the submit button from the Amazon web page - the app does not submit to Amazon, that power and decision is always yours.  Your review text is saved locally and any media saved locally as well (If you have that option enabled in settings).  
- **Automatic report download:** the app can fetch your itemized report (XLSX) from your Vine account page on a schedule you choose (every 24 hours by default; 0 turns it off). It only contacts Amazon when a check is due. When opening the app if it has been more than 24 hours since the last check, it will perform the check.  If left open, the app will check roughly 15 minutes after the 24 hour mark since the last check has passed.
- **Export:** save the items listed on Items & Reviews, with your review text, as an Excel workbook or CSV file.
- **Import by hand:** you can also download the report from Amazon yourself and import the file.  Use this if you are loading a previous years data.
- Your data stays on your PC, in a single SQLite database file. Backups are made automatically before imports.

## Download and run

Go to [**Releases**](../../releases/latest). Download **`RollingVineStats-Setup.exe`** and run it.

- **Installer.** Installs for your Windows user only (no administrator password needed), adds Start menu and desktop shortcuts, and keeps itself up to date: when a new version is released, it downloads in the background and installs the next time you close the app (or right away, with **Restart to update**). Uninstall from **Settings → Apps → Installed apps**.

You don't need to install .NET first.

Windows SmartScreen may say *"Windows protected your PC"*, because the files aren't code-signed. If that's acceptable to you, click **More info → Run anyway**.

**Requirements:** Windows 11, 64-bit. Windows 10 should work too, but it hasn't been tested. The app uses the Microsoft Edge WebView2 runtime for its Amazon pages. It's already part of Windows 11 and most up-to-date Windows 10 PCs; if it's missing, get it from [Microsoft](https://developer.microsoft.com/microsoft-edge/webview2/).

### Where your data lives

- **Statistics database, backups, downloaded reports and review photos/videos:** `Documents\Rolling Vine Stats`. Settings has a button that opens this folder. If your Documents folder syncs (OneDrive, Nextcloud…), your data syncs along with it.
- **Amazon sign-in (the app's own browser profile):** `%LOCALAPPDATA%\Rolling Vine Stats\Browser`. This profile is separate from your normal Edge or Chrome sign-ins.
- **The installed app itself:** `%LOCALAPPDATA%\RollingVineStats`. Uninstalling removes this folder but leaves your data in Documents.

Settings → About shows which version you have and whether it's the installed copy or one you built yourself.

### Signing in to Amazon

The first time the app needs Amazon, it shows Amazon's real sign-in page in its own window. Two-step verification works as usual. Passkeys work when they're stored in Windows Hello, on your phone, or in a password manager that integrates with Windows. They don't work when they're stored only in a browser extension. Tick **"Keep me signed in"** so the automatic download rarely needs you.

## Build it yourself

You need the [.NET 10 SDK](https://dotnet.microsoft.com/download).

```powershell
git clone https://github.com/TXJustin/rolling-vine-stats.git
cd rolling-vine-stats
dotnet test tests/RollingVineStats.Tests
dotnet run --project src/RollingVineStats.App
```

To build a single exe you can keep and run anywhere (it doesn't update itself):

```powershell
dotnet publish src/RollingVineStats.App -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -o publish
```

Pushing a tag such as `v1.1.0` makes GitHub Actions build the installer and publish it as a Release (see `.github/workflows/release.yml`). The installer and automatic updates use [Velopack](https://velopack.io). Installed copies update from the repository that built them, so if you fork this and publish your own releases, your users get your updates. A copy you build yourself with the commands above has automatic updates turned off.

### Project layout

| Folder                         | What's in it                                                                       |
| ------------------------------ | ---------------------------------------------------------------------------------- |
| `src/RollingVineStats.Core`    | Data store (SQLite + Dapper), Amazon report reader (ClosedXML), 180-day statistics |
| `src/RollingVineStats.App`     | WPF user interface (Windows 11 Fluent theme), WebView2 browser windows             |
| `tests/RollingVineStats.Tests` | xUnit tests                                                                        |

## License

[MIT](LICENSE)
