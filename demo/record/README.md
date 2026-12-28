# Pictures of the README

Remakes `docs/media/` from the running demo. Needs Google Chrome and `ffmpeg`.

```sh
demo/up.sh
cd demo/record
npm install playwright-core
node shots.mjs          # the still pictures
node remote-build.mjs   # the build in screen, about a minute
node logs.mjs           # the logs side by side
```

Look at every picture before it is committed. The cut in `shots.mjs` for the ssh page leaves out the panel below it, which prints
the path of this repository on your PC.
