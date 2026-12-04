# Users and permissions

## Users

The admin, made at setup, may do everything. Add other people under **Settings → Users**, giving each only what they
need. Editing someone changes what they may do, and can set a new password for someone who's forgotten theirs, which
signs them out everywhere; the rest of their login is theirs. Nobody can give a permission they don't have, and only
the admin can change the admin's account. Removing someone signs them out and revokes their API keys.

Everyone changes their own username and password under **Settings → Your account**, at the top of Settings, giving
their current password. A new password signs them out everywhere else.

## What each permission allows

| Permission | Allows |
| --- | --- |
| **Browse** | Seeing the platforms and games, what's in the library, what's arriving and what's running |
| **Download** | Getting games through the retrievers, accepting, rejecting and retrying downloads, setting each platform's regions, and ignoring games |
| **Play** | Playing games from the library in the browser |
| **Review** | Looking over files under Review, linking a file to its game, and keeping or deleting them |
| **Tidy files** | Renaming, moving and converting files in the library |
| **Scan** | Scanning the library, and pausing, cancelling and reordering tasks |
| **Settings and plugins** | Changing settings and plugins, and reading the log |
| **Webhooks** | Managing webhooks. On a key, it lets the app make and revoke its owner's keys |
| **Manage users** | Adding, changing and removing other users |

Someone who just plays needs Browse and Play. Buttons for what someone may not do don't show.

## API keys

Apps use a key from **Settings → API keys**, sent in the `X-Api-Key` header. Everyone makes their own, whatever else
they may do. A key belongs to whoever made it and can never do more than they may: if their permissions shrink, or
they're removed, so does the key. **Everything you may do** gives a key all its owner's permissions, now and later. A
key can make and revoke keys only if it has **Webhooks**. The admin also sees everyone else's keys, under **Other
people's keys**, and can revoke any of them. The API reference is at `/api/docs`.

## A lost admin password

Start Romdex once with `Romdex__ResetLogin=true`, open the web app and set a new password, then remove the variable
and restart. Other users, and everyone's keys, are kept.

Next: [Plugins](plugins.md).
