# Running an election

How the index is taken through a general election: its candidates when nominations are declared,
then its result. Written for New South Wales, 13 March 2027; the steps are the same anywhere.
Commands are run from `apps/auspol`.

An election has a **stage**. At `nominations` its candidates are declared and nothing is counted:
it is shown beside the parliament it will replace, which stays as its last result left it. At
`final` it is a result, and its parliament takes over. The stage is in the register
(`data/elections/<jurisdiction>.json`); an entry with no stage is a result.

The commission's site turns scripts away, so its pages are saved by hand, in a browser, into a
folder outside the repository. Nothing here fetches from it.

## Before nominations

- Are the boundaries the last election's? If so the new election's `boundaries` is the same layer
  (`nsw-2023`). If there has been a redistribution, a new layer is drawn first (QGIS, as for any
  election): the checks hold every candidate list to the layer's electorates, and fail without it.
- Rehearse (below), so that nothing in these steps is being run for the first time.

## Nominations are declared

1. Put the election first in `data/elections/nsw.json`:

   ```json
   { "id": "nsw-2027", "heldOn": "2027-03-13", "seats": 93,
     "sourceUrl": "<the commission's page of candidates>",
     "boundaries": "nsw-2023", "stage": "nominations" }
   ```

2. Write `data/contests/nsw/2027.json`: the general election in every district, each with its
   candidates in the commission's order (the ballot paper's, once drawn) and no figures. The
   file's shape is at the top of `scripts/contests.py`. **The reader that makes this from the
   commission's list is not written yet**: the list's format is not known until it is published.
   Save the list into a folder and the reader is written against it.
3. Check it: `python3 -I scripts/contests.py nsw 2027`. It wants every district of the layer once,
   every candidate named once with a party, and not a figure anywhere.
4. `python3 -I scripts/build_seed.py` checks everything together. The seed migrations must come
   out unchanged (`git status`): an election in progress is not in the seed.
5. Look at it locally (`npm run dev`), then
   `python3 -I scripts/push.py http://localhost:8787 nsw-2027`: `/nsw` (the line for the
   election), `/nsw/2027`, an electorate, a party.
6. Send it to the live site, and commit the two data files:

   ```sh
   AUSPOL_ADMIN_KEY=... python3 -I scripts/push.py https://auspol.wt.fail nsw-2027
   ```

The first time, the live site needs this branch deployed and migration `0005` applied
(`npx wrangler d1 migrations apply auspol-db --remote`, then `npm run deploy`).

**A correction** (a candidate withdraws, the ballot order is drawn): change the file, check, push
again. A push replaces the whole election in one step.

**Sent by mistake:** `python3 -I scripts/push.py <site> --withdraw nsw-2027` takes the election
and everything under it off the site. It refuses to take a jurisdiction's only result.

## Polling day

Nothing to do. Once the polls have closed the pages say that the count is under way. No figure is
shown until the result is loaded.

## The result is final

1. Save two pages of each district from the commission's results into a folder: its
   first-preference summary and its distribution of preferences (186 pages), under any names.

   ```sh
   python3 -I scripts/sources/nsw.py 2027 --saved <folder> --list   # what is saved, what is wanted
   python3 -I scripts/sources/nsw.py 2027 --saved <folder>          # writes data/contests/nsw/2027.json
   ```

   Nothing is written until every district has both pages.
2. In the register, take `"stage"` out of the entry and enter what no count says: `government`,
   `governmentKey`, `status`, `head`, `summary`, `nextDue`, the `parties` lines (see `nsw-2023`),
   and `sourceUrl` (the results).
3. `python3 -I scripts/contests.py nsw 2027`, then `python3 -I scripts/build_seed.py`: the seed
   now holds the election, and the migrations it writes are committed with the data.
4. `python3 -I scripts/portraits.py nsw --raw <directory>` for photographs of the new members.
5. `python3 -I scripts/push.py <site> nsw` sends the election and the portraits: local first,
   then live.

After that the parliament is kept up like any other (`scripts/update.py`): by-elections are read
once the commission, or the Internet Archive's copy of it, has them.

## Rehearsing

`scripts/rehearse.py` replays the latest election a register holds, on a local site only, through
the same checks, rows and import as the real thing:

```sh
python3 -I scripts/rehearse.py http://localhost:8787 nsw-2023 before        # 2019's parliament sits
python3 -I scripts/rehearse.py http://localhost:8787 nsw-2023 nominations   # 2023's candidates, no figures
python3 -I scripts/rehearse.py http://localhost:8787 nsw-2023 final         # the result: as it was
```

What it shows at `nominations` is the result's candidates with the figures left out, not the
commission's list as declared; nothing is written to `data/`. The election before has to be in
the index: the Northern Territory's 2024 election is replayed (`nt-2024` in place of `nsw-2023`)
over its 2020 one, which was read from pages saved by hand as New South Wales' will be:

```sh
python3 -I scripts/sources/nt.py 2020 --saved <folder> --list   # which pages are saved, which are wanted
python3 -I scripts/sources/nt.py 2020 --saved <folder>          # data/contests/nt/2020.json
```
