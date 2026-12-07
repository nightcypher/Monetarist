# Setting up the shared Monetarist sheet

The illustrated version of these steps, with a "Copy script" button, is the Monetarist Setup page:
https://claude.ai/artifact/3CqfHkGfb3oU521hHC6ujb

## Once, by one person (about 5 minutes)

1. Open <https://sheets.new>, name it "Monetarist trips".
2. **Extensions → Apps Script**. Replace everything in the editor with `Code.gs` and save.
   Nothing in it needs editing.
3. **Deploy → New deployment → gear → Web app**. Set **Who has access: Anyone**, press **Deploy**,
   then allow access (**Advanced → Go to … → Allow**). The script is marked `@OnlyCurrentDoc`,
   so it can only open this one sheet.
4. Open the **Web app** link yourself straight away. The first visit creates the secret key and
   shows a welcome page with a **Game link** and a **Dashboard** link.

## On each PC (30 seconds)

`/monetarist config` → **Role and sharing** → choose **Buyer** or **Seller** → copy the Game link →
**Paste link**. It shows **Connected**.

The seller's game writes its home world to the sheet, so the buyer doesn't set a sell world.
The buy list and **Start trip** are shared: change them in either game.

## Changing the script later

Use **Deploy → Manage deployments → Edit (pencil) → Version: New version → Deploy**, so the
links stay the same. The key is kept in the script's properties and survives redeploys.
