<p align="center">
  <a href="https://pcaptr.com/?utm_source=github&utm_medium=readme&utm_campaign=playnite-plugin&utm_content=banner">
    <img src="docs/banner.png" alt="PCaptr: easy clips and screenshots for PC gaming" width="860">
  </a>
</p>

<h1 align="center">PCaptr for Playnite</h1>

<p align="center">
  Your <a href="https://pcaptr.com/?utm_source=github&utm_medium=readme&utm_campaign=playnite-plugin&utm_content=intro">PCaptr</a> clips and screenshots inside Playnite: in every theme, shareable from the couch.
  <br><br>
  <a href="https://github.com/hung-eggie-do-covergo/playnite-pcaptr/releases/latest"><img alt="Release" src="https://img.shields.io/github/v/release/hung-eggie-do-covergo/playnite-pcaptr?color=c43f55"></a>
  <a href="https://github.com/hung-eggie-do-covergo/playnite-pcaptr/actions"><img alt="Build" src="https://github.com/hung-eggie-do-covergo/playnite-pcaptr/actions/workflows/build.yml/badge.svg"></a>
  <a href="LICENSE"><img alt="License" src="https://img.shields.io/github/license/hung-eggie-do-covergo/playnite-pcaptr?color=f28919"></a>
</p>

## Features

- **Your captures in any theme.** PCaptr clips and screenshots show up in
  [ScreenshotsVisualizer](https://github.com/Lacro59/playnite-screenshotsvisualizer-plugin), so every theme and add-on
  that shows its media shows yours too, under the right game. The Selene theme's captures show them as well.
- **Share from Playnite.** Pick clips or screenshots for a game and send them to the targets you set up in PCaptr
  (Discord, YouTube, Fireshare, Immich, cloud drives). You can see where each item is already shared, cut a clip
  to its last 30 or 15 seconds, and get the link on your clipboard.
- **Controller first.** Everything works with a pad in fullscreen mode and with a mouse in desktop mode.
- **Deletes are safe.** Deleting a PCaptr item in ScreenshotsVisualizer moves it to PCaptr's trash, where you can
  restore it.
- **Tells PCaptr what you play.** Game start and stop go to PCaptr, so clips land under the right game.

## Install

Easiest: open PCaptr and choose **Settings › Playnite › Add to Playnite**. PCaptr also offers this during setup.

Or download the `.pext` from [Releases](https://github.com/hung-eggie-do-covergo/playnite-pcaptr/releases/latest) and open it with Playnite.

Requires [PCaptr](https://pcaptr.com/?utm_source=github&utm_medium=readme&utm_campaign=playnite-plugin&utm_content=requires)
running on the same PC, and Playnite 10. ScreenshotsVisualizer 3.5 or newer and Selene Core 1.5.8 are optional.

## Use

- Game menu › **PCaptr**: Open clips, Save clip, Share clip…
- Main menu: Open PCaptr, Share PCaptr media…
- **X** on a PCaptr item in a ScreenshotsVisualizer strip shares it.

| Button | Action |
| --- | --- |
| D-pad | Move |
| A | Select |
| X | Share |
| Y | This game / all games |
| B | Back |

Theme authors can bind `{PluginSettings Plugin=PCaptr, Path=OpenCommand}`, plus `OpenGameCommand`, `SaveCommand` and
`ShareCommand`.

## Build

```sh
dotnet test tests   # unit tests (net8.0, any OS)
./pack.sh           # builds net462 and writes dist/PCaptr-<version>.pext
```

## License

MIT. PCaptr itself is a separate app: [pcaptr.com](https://pcaptr.com/?utm_source=github&utm_medium=readme&utm_campaign=playnite-plugin&utm_content=footer).
