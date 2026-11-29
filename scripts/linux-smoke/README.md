# Linux smoke screenshots

Builds the Linux app inside a Docker container, starts it on a virtual X display (Xvfb) and
saves a screenshot. It lets you check UI changes to the Linux build from any machine that has
Docker, including Windows.

```bash
scripts/linux-smoke/run.sh /tmp/smoke 15 start /root/Documents
# -> /tmp/smoke/start.png and /tmp/smoke/app.log
```

Arguments: output folder, seconds to wait after launch (default 15), screenshot name, then any
arguments for the app itself (here, the folder to open).

## Driving the UI

Optional scripts placed in the output folder are sourced inside the container:

- `setup.sh` runs **before** the app starts. Use it to create files, write
  `~/.config/WinnuxExplorer/settings.json` (e.g. `{"displayMode":"TilesView"}`) or fill the
  trash (`trash-put`).
- `actions.sh` runs **after** the wait, before the final screenshot. Use `xdotool` to click and
  type, and `import -window root /out/name.png` for extra screenshots:

  ```bash
  xdotool mousemove 510 355 click 1
  xdotool key F2
  import -window root /out/editing.png
  xdotool type --delay 80 "new name"
  xdotool key Return
  ```

The screen is 1400×900 and the window opens centred at 1050×630, so coordinates are stable
between runs. Crop with ImageMagick (also in the image), e.g.
`convert shot.png -crop 830x170+380+330 +repage crop.png`.

## Limits

The container has no system D-Bus, so udisks2 (drive mounting/eject) falls back to `lsblk`,
and there's no desktop session (no portals, no real clipboard manager).
