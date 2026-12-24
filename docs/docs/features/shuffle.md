---
title: Shuffle
sidebar_position: 2
---

# Shuffle

ImmichFrame picks images at random, but only among those it has not shown yet. An image comes up again
once every other matching image was shown. Then a new round starts.

- **All devices share one round.** Accounts on the same Immich server share it too.
- **An image counts as shown when a device requests it.** The web view loads up to five images ahead,
  so reloading the page can skip a few of them for this round.
- **New images join the current round.** ImmichFrame refreshes its list of images every
  `RefreshAlbumPeopleInterval` hours (at least 5 minutes apart).
- **Memories have their own round per day.** An image can therefore appear as a memory and as part of
  the normal round.

## Restarts

The images already shown are stored in `shuffle.db` in the config directory (`/app/Config` in Docker).
Mount that directory as a writable volume to continue a round after the container is restarted or
rebuilt. With a read-only config directory the shuffle still works, but every restart begins a new round.

To start a new round yourself, stop ImmichFrame and delete `shuffle.db`.
