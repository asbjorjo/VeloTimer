# Team pursuit pacing

Status: phases 1 (teams), 2 (pacing), 3 (targets and comparison), 4 (live) and 5 (power) built. The live view is not tried at a track yet. The pacing is checked on two real rides by a team of four. Requested by the owner on 2026-12-30, who confirmed the
[decisions](#decisions) the same day. Surveyed `develop` at 2.18.7.

## Ask

Riders practise team pursuits, typically 4000 m, and need to check the pacing of the group. Let them analyse their
statistics as a team.

## Summary

- **The passings already hold the answer.** Riders in a line cross each timing loop 0.1 to 0.2 s apart, and times are stored to
  the millisecond. That is enough to see who leads, when they change and how close the line is.
- **What is missing is permission and a shared view.** A rider can only open their own sessions, and each session shows one
  rider's laps. Those laps mislead in a team: a rider's lap reads slower in the lap where they swing off, although the
  team kept its pace.
- **Riders form a team and share only what they ride together.** Everything else in their sessions stays private.
- **First useful version:** phases 1 and 2, teams and the pacing page for one effort.

## What riders and coaches need to see

| Question | Answer on the page |
| --- | --- |
| Did we hold the pace? | Team lap and half-lap times against a target, with the running difference |
| Who lifted or dropped the pace? | Pace of each turn at the front, against the turn before |
| Were the turns right? | Length of each turn, and each rider's share of the front |
| Did the changes cost us? | Pace through each change, and how long the rider took to get back on |
| Did the line hold together? | Gap between riders at every loop, and where a gap opened |
| Who was struggling? | A rider whose gaps grow, whose turns slow down, or who leaves the line |
| Are we improving? | Efforts side by side |

Published work points the same way:

- The official time is [the third rider's front wheel][uci], and half laps are timed on that rider too.
- In a [wind tunnel][barry], riders 2 to 4 had 45, 55 and 57 % less drag than alone. Leading is therefore by far the hardest
  place, and turn length is the main way to spread the load.
- [Models of the pursuit][wagner] treat changes as happening in the banking, which makes the half lap the natural step.
  In
  their 3000 m example, choosing the turn lengths as well as the power gave the fastest result.
- [The USA team's model][usa] planned who leads, for how long, and when the fourth rider drops off, in half and quarter laps.
- [Canada's performance staff][canada] say that a tenth of a second in a lap matters, and get a timing report on every ride.

## What the timing data shows

### Checked on real rides

Three 4000 m rides by two riders taking turns, from public results at Sola, two of them read at two loops half a lap apart:

- One rider was in front for several laps, then the other. The rides had ten changes, and in the two rides read twice both
  loops gave the same turns.
- The rider behind was mostly 0.13 to 0.17 s back, about two metres from transponder to transponder.
- In the lap of a change, the rider swinging off had a lap 0.13 to 0.21 s slower than the front of the pair. That is
  the misleading lap above, as large as the pacing errors riders look for.

Two rides by the same team of four, 4000 m and 3000 m, also from public results at Sola, run through the phase 2 calculation:

- The loops missed nobody: about 200 readings at Red and Green while the riders were in or just behind the line.
- Turns, team time and gaps agree with the readings, and Red, Green and Finish together give the same turns as Red and Green alone. Each ride
  had five turns, from one to six laps, and finished with three riders after the first leader swung off for good.
- Gaps in the line were mostly 0.14 to 0.20 s, until the sprint for the line.
- With any one reading taken out, a change moved half a lap at most and no wrong time was shown. With only Red and Green, a turn of one lap
  could then disappear into the one before. With Finish as well it did not.
- The front was 0.16 to 0.20 s slower in every half lap with a change. Nearly all of that is the gap the new leader already had, so turns and
  change cost now leave it out. What is left is between -0.02 and 0.08 s.

**Not checked:** more teams than one, a standing start by a team of four, and four riders close together all the way to the finish.

### Limits

- **Changes are seen between loops, not as they happen.** On Sola's layout Red, Finish and Green are on the straights, and
  the 200m and 100m loops are in the bends, where a change may be half done. A change is counted when the new leader is
  still ahead at the next loop.
- **Gaps are between transponders**, so they include about a bike length and depend on where each one is mounted. The page
  shows seconds, and never a wheel gap in centimetres.
- **A standing start has no gun time.** The clock starts when the transponders first cross the loop, slightly after the start.
  The opening half lap and the total are marked as estimates.
- **The team time is not official.** It uses the third transponder, not the third front wheel.
- **Every rider needs their own registered transponder.** A missing rider changes who appears to lead, so the page must
  say when a member was not timed. Somebody who is not in the team is never shown, only that an unknown rider was in the line.

## How it works for riders

### Teams

A team is a lasting group: a name, its members and optionally a coach. It is separate from the teams in Challenges, which belong
to one challenge and lock at its start.

- Any rider can create one and becomes its manager. Others join through an invite link, like coaches do today, so
  there is no searchable list of riders.
- **Joining shares the efforts you ride with the team, from the day you join.** The join page says so before you accept.
  The day is the one at the track. Someone who leaves stops sharing at once, and coming back does not share again what they rode
  before they left.
- Members see only the stretch ridden together: loop times, order, gaps and pace of the members in the line. They do not see
  the rest of each other's sessions, personal bests or weight, and power only from those who [share it](#power).
- A team's coach sees the same as members. Seeing a rider's whole sessions still needs that rider's own coach invite.
- Leaving stops the sharing at once, also for earlier efforts. The remaining members then see that a rider is missing.
- A team has at most 12 members. A rider can be in several.

### Power

Riding behind takes about a third less power than riding in front, so watts tell what a turn and a place in the line cost.

- **A separate choice, off until the rider turns it on**, for each team on the team's page. Only the rider can change it, and it covers every
  effort they share, also earlier ones. A new stay in the team starts with it off. Coaches cannot turn it on.
- The pacing page shows average watts in front, behind others, by place, for the whole effort and for each turn. A rider always sees
  their own, marked "Only you see this" when it is not shared.
- Averages only. Power second by second, heart rate and weight do not leave the rider's own pages, and watts per kilogram is left out for that reason.
- A stretch between two loops counts for a place only when the rider had it at both, so a change does not blur the figures.
- Not in the CSV or the comparison, which are easily passed on. See [the contract](../api/team-efforts-contract.md#power).

### Finding efforts

No start button. VeloTime looks for stretches where at least two members ride in a line:

1. Two riders are together when they cross the same loop within 1 s of the rider ahead. The line can stretch from first
   to last.
2. A stretch lasts from the first loop to the last where that holds, and is kept from 1000 m up. One missed reading does not end it.
3. Within it, the fastest 4000 m of the team is suggested as the effort. Members can choose another distance (1000, 2000 or
   3000 m, or the whole stretch) and move the start.

A slow warm-up in a line is also a stretch, so the list shows the pace and puts the fastest first. The 1 s limit and the
minimum distance are starting values to tune on real rides.

### The pacing page

`/me/teams/{team}/efforts?start&metres`, from top to bottom:

1. **Result**: team time, average lap, fastest and slowest lap, air density. With a target also the difference from it.
2. **Pace**: a chart of half-lap times with their average, or the target when there is one, and one colour per leading rider, so a surge or a fade is seen
   together with who made it. Table underneath, with laps and the running difference.
3. **Turns**: one row per turn: rider, laps led, average lap, change from the previous turn, and time to get back on.
4. **Line**: the order at every loop with the gap to the rider ahead. Opened gaps are marked.
5. **Riders**: share of the front, average pace in front, average gap, and where they left the line.

On phones the turns come first and the pace table is collapsed.

**Definitions**

| Figure | Definition |
| --- | --- |
| Team pace | Time between the first member crossing a loop and the first member crossing it one lap (or half lap) later. The old leader's way to the back is not in it, but a change adds the gap the new leader had |
| Team time | First member over the start to the third member over the finish. The second counts for a pair, and the page says which |
| Turn | The time a rider is first at consecutive loops, counted in half laps. Its average lap leaves out the gap of the rider who takes over |
| Change cost | Team pace in the half lap of the change, against the mean of the half laps before and after, without the gaps the new leaders had |
| Back on | Time from last being first to being last in the line and within 1 s of the rider ahead |
| Off the line | More than 1 s behind the rider ahead until the end of the effort. Dropping the fourth rider can be planned, so it is a fact, not a fault. Others see them for one more lap |

Half laps need two loops half a lap apart. Sola has Red and Green. Tracks without such a pair show whole laps only.

### Target

The team has one target time for each of 1000, 2000, 3000 and 4000 m, with an optional opening lap from a standing start. It counts for
all efforts over the distance, earlier ones too, and everyone in the team can change it, coaches included. `TeamSchedule` in the WebUI
spreads it over the laps: the opening lap first, then every lap the same. After a flying start the first lap is like the others. Without
a target, the effort is compared with its own average after the opening lap.

### Comparing efforts

From the pacing page a rider picks another effort over at least the same distance. The page puts them side by side: team time, laps,
turns, changes, gaps and air density with the differences, a chart with both lap by lap, and the turns. On tracks with different lap
lengths the laps are not compared.

### Names and notes

What was ridden together at one time has a name and a note, the same for every distance in it. Anyone in the team can change them. They are
kept by time and riders, because the rides are worked out on every read. They go with the statistics profile of the person who last saved them.

### Trend

One dot for each time the team rode a distance together, with the best of each day joined by a line, and the target. The page reads four
weeks at a time, half a year at first and up to two years back. Tracks of odd length are moved to the distance at the same speed.

### CSV and the session page

An effort downloads as CSV with a row for each rider at each loop. A rider's own session page lists what they rode with their teams then,
with links to the pacing.

### Live

For the coach trackside, from the button "Live" on the team's page. A phone shows the difference from the target and the last lap in large
figures, then distance, time, the line now, the laps and the turns, newest first. The screen stays on.

- **An effort appears by itself** once two riders of the team have ridden 500 m in a line (the pacing page asks for 1000 m), and stays for 30
  minutes. It counts from where the line began, which is right for a standing start.
- **For a flying start** the coach presses "Start now" as the riders cross the line. The nearest loop counts, and buttons move it one loop
  earlier or later. The start is in the address, so a reload goes on with the same effort.
- The team time comes when the rider who decides it is read. Then a button opens the pacing page of the effort.
- Riders in two lines at the same time are two groups; the coach picks one, and the page follows its riders.
- A change of leader shows one loop late, because only the next loop tells it from a rider who swings up. A rider whose reading is on
  its way shows as "not timed" for a moment.
- Not included: spoken lap times, watts, and other riders in the line. The pacing page tells the last two afterwards.

## Design

### Access: teams and who may see them

- Two tables: the team (name, links) and each person's stay in it (rider or coach, manager or not, joined, left). The contract is
  [Riding teams](../api/access-contract.md#riding-teams).
- Only riders count in the line. A coach gets the view without being timed.
- **Being in the team is what opens it, not a grant.** The first draft had an object type `team` with roles and permissions. Every
  rider in a team would then hold a permission, and holding any permission opens the lookups meant for administrators. It
  would also have put teams in the role lists for notices and invites.
- The team has two links, one for riders and one for coaches. Each works for several people until a manager replaces it, as
  the link of a challenge team does.
- `GET /teams/{id}` returns the people and when each joined, for anyone in the team. Statistics calls it with the caller's own
  token.

**Why not reuse coach access:** four riders would need twelve coach grants, each opening every session. **Why not reuse challenge
teams:** they end with the challenge and share a score, not a ride.

### Statistics: working out an effort

- `GET /teams/{teamId}/efforts?from&to` lists stretches, and `GET /teams/{teamId}/efforts/detail?start&metres` works one out:
  [Team efforts](../api/team-efforts-contract.md).
- Both read the members' existing samples by transponder and time, which already has an index. Ownership limits
  (`OwnedUntil`), hidden facilities and derny periods apply as on the session page.
- Each member's rides count only from the date they joined.
- **Worked out when read, nothing stored and no recompute.** At most 12 members and 31 days per list. Measure before adding a cache.
- The line analysis is a pure class, `TeamLine`, fed with (rider, loop, time). It gets unit tests without a database.
- Targets are kept by team and distance. Names and notes are kept by team, time and riders, so they survive a recompute.

### Live stream

`GET /teams/{teamId}/live?metres&start` sends the state of the effort when it changed: [Live](../api/team-efforts-contract.md#live).

- **A stream of its own, not the squad stream.** The squad stream needs coach access to each rider and opens all they ride. A coach in a
  team has no such access and sees only what the team rides together.
- It listens for the same hints as the rider streams, reads again and works the effort out with `TeamLine`, as the pacing page does. Nothing is stored.
- Access is asked again every 30 seconds, so leaving the team closes the stream.

### WebUI

"Teams" under My riding, the join page, and the pacing page. Later, the session page links to a team effort when the set was one. New
texts in both languages, plus a What's new item.

Speed skating has a team pursuit too, also timed on the third skater. Nothing here depends on cycling except the default distances,
so it can follow when that sport is live.

## Phases

| Phase | Scope | Size |
| --- | --- | --- |
| 1. Teams | Access model, contract, invite link, join, leave, coach, `/me/teams` | Medium |
| 2. Pacing | `TeamLine`, effort list and pacing page | Large |
| 3. Targets and comparison | Built: saved target, two efforts side by side, names and notes, trend, CSV, link from the session page | Medium |
| 4. Live | Built: lap, difference from target, the line and turns for a coach trackside, on a stream of its own | Medium |
| 5. Power | Built: watts in front and in the line for riders who upload recordings and separately agree to share them | Medium |

Phases 1 and 2 are released together, because a team without the pacing page gives riders nothing. The menu entry and
What's new come with phase 2.

Deploy order: Access migration and API, Statistics API, then WebUI. All changes are additive.

## Risks

- **Missed readings with four riders close together.** One missing time must read as "not timed", never as a change of
  leader. If misses are common, the order needs smoothing over several loops.
- **Two teams on the track.** Only members count in the line, so another team is never mixed in. Other passings are used for one
  thing: to say that an unknown rider was in the line, as the clear-air check does today.
- **Sharing by mistake.** Members can see when they rode together. The join page has to be clear, and leaving has to be easy.
- **Small differences look important.** Half laps are shown to a hundredth of a second. Text says what happened, not who
  is to blame.

## Tests that decide it works

- Four riders with known turns give the right order, turns and changes, also with one reading missing at any loop.
- A change does not alter the pace of the turns or cost anything when the line keeps its speed.
- A member never sees another member's passing outside the shared stretch, from before they joined, or after they left.
- An unknown rider in the line is never named.
- The team time equals the third member's finish minus the first member's start.
- A transponder that changed owner mid-session counts for each owner's part only.
- A live effort never shows a turn that the finished effort does not have, after any reading.
- A recompute keeps targets and notes on the right effort.

## Decisions

All confirmed by the owner (2026-12-30).

1. **What members share**: only efforts ridden together, from the day they join.
2. **Who makes teams**: any rider, by invite link.
3. **Team time**: third rider, as in the rules. Second for a pair.
4. **Finding efforts**: automatic, with the fastest 4000 m suggested and adjustable.
5. **Order**: teams and the pacing page first, then targets, live and power.
6. **Subscription**: part of the Website subscription, as sessions and challenges are.

## Sources

[UCI track rules][uci] (articles 3.2.077 to 3.2.092), [drag in a team pursuit][barry], [pacing strategies for team pursuit][wagner],
[the USA team's planning model][usa], [The art of the team pursuit][canada].

[uci]: https://assets.ctfassets.net/761l7gh5x5an/7IE4WjTvQLqeRF5aniDP34/886f3c73d9f0241465b71f9e2e0833d8/PART_3_E_-_As_of_01.09.2026.pdf
[barry]: https://flair.monash.edu/publications/pdfs/BaBuThShBr_SpEn_2015.pdf
[wagner]: https://arxiv.org/pdf/1104.0775
[usa]: https://pubsonline.informs.org/doi/pdf/10.1287/inte.2025.0283
[canada]: https://cyclingcanada.ca/?p=47653
