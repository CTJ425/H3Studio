# H3Studio SwarmUI extension

Back end of H3 Studio, run inside SwarmUI: storyboard planning with Gemma (llama.cpp),
keyframes, storyboard videos, image and video generation (MiniMax-H3), one GPU queue
for all of them, and the system monitor API. The web UI in `deploy/studio-ui` calls the
`H3Studio*` APIs through nginx.

## Install

SwarmUI builds every folder in `src/Extensions`. Link this one in:

```bash
swarmui-extension/link.sh ~/Project/SwarmUI   # default path
systemctl --user restart swarmui              # rebuilds the extension on start
```

`H3Studio.csproj` is copied (SwarmUI's build resolves `../../` from the real project
folder, so the folder itself cannot be a symlink); every other file is a symlink back
here. Run `link.sh` again after adding or renaming a file.

## Files

| File | What it does |
| --- | --- |
| `H3StudioExtension.cs` | Registers the APIs and the storyboard tab |
| `StoryboardPlanner.cs` | Gemma planning, shot rewriting, zh/en translation |
| `KeyframeGenerator.cs` | Keyframe images for keyframe mode |
| `StoryboardRunner.cs` | Storyboard video jobs (keyframe and chain modes) |
| `GenerateJobs.cs` | Image and video jobs; the engine list (add LTX-2.5 here) |
| `GpuQueue.cs` | One FIFO queue for all GPU work |
| `SystemMonitor.cs` | CPU, RAM, disk, GPU (xe driver) and llama.cpp stats |
| `Assets/`, `Tabs/` | The older in-SwarmUI storyboard tab |
