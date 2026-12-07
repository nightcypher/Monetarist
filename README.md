# Monetarist

A read-only Dalamud plugin for cross-data-centre market runs. It shows your buy list while you
travel: how many of each item you have, your max buy price, the live sell price from
[Universalis](https://universalis.app), and the profit per unit after both market taxes.

Two players on different PCs can share one trip. The buyer's market board purchases are
recorded automatically and appear on the seller's screen and on a web dashboard, through a
Google Sheet that one of you sets up once.

Monetarist only reads the game. It never buys, moves, trades or sends input for you.

## Install

1. In game, type `/xlsettings` and open **Experimental**.
2. Under **Custom Plugin Repositories**, paste
   `https://raw.githubusercontent.com/nightcypher/Monetarist/main/repo.json`,
   tick **Enabled**, press **+**, then **Save and Close**.
3. Type `/xlplugins`, search for **Monetarist**, and press **Install**.

## Use

- `/monetarist` shows or hides the trip window. `/monetarist config` opens settings.
- Paste a shopping list into **Buy list**: either the flip-tracker scanner's **Copy list** text,
  or one item per line as `name, max price, quantity[, HQ]`.
- Press **Start trip** before you leave, so items you already own don't count as bought.

### Roles

| Role   | For                                                             |
|--------|-----------------------------------------------------------------|
| Solo   | One character travels, buys, comes home and sells.              |
| Buyer  | This character buys; another character on another PC sells.    |
| Seller | This character receives the items and sells them.               |

Buyer and Seller share a trip through the Google Sheet in [`sheet/`](sheet/). See
[`sheet/SETUP.md`](sheet/SETUP.md) for the five-minute setup.

## How prices are worked out

Sell prices use the median of up to 60 sales from the last week on the sell world. Sales more than
3× the median (usually gil being moved between players) are ignored; cheap sales are kept because
they're real supply. Profit per unit is the sell price minus seller's tax, minus what you paid
(or your max price, plus buyer's tax, before you've bought any).

## Build

```
dotnet build -c Release
```

Needs the .NET 10 SDK and Dalamud's dev files in `%AppData%\XIVLauncher\addon\Hooks\dev`.

## License

AGPL-3.0-or-later. See [LICENSE.md](LICENSE.md).
