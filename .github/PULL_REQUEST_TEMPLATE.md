## What changed

<!-- One idea per pull request. Link the issue if there is one: Closes #123 -->

## Why

## How I checked it

<!-- Tests run, what you tried in the app, which OS. Screenshots for visible changes. -->

## What it does not do

<!-- Limits, untested parts, follow-ups. -->

## Checklist

<!-- Strike through (~like this~) what does not apply. -->

- [ ] The title is a Conventional Commit, such as `fix(library): …` (the release changelog is built from it).
- [ ] `dotnet test` is green; new behaviour and fixes have tests.
- [ ] I tried it in the app on a scratch library, not my own music.
- [ ] No user data can be lost or overwritten by this (scan, import, migration, write).
- [ ] Anything that touches the network is optional and explained.
- [ ] New texts are in `Strings.resx` with a translator comment (the other `Strings.*.resx` files come from Crowdin).
- [ ] The docs that describe it are updated (`README.md`, comments).
