# Connect Gmail and Google Calendar (read-only)

JARVIS can read today's calendar and your new email for the morning briefing, or when you ask
("what's on my calendar", "any new emails"). It asks Google for **read-only** access only. It can't
send, reply, delete, or change anything.

You do this once. It takes about ten minutes.

## 1. Make a Google Cloud project (free)

1. Go to https://console.cloud.google.com and sign in with the Google account you want JARVIS to read.
2. At the top, click the project picker, then **New project**. Name it `JARVIS` and click **Create**.

## 2. Turn on the two APIs

In the search bar, find and **Enable** each of these:
- **Gmail API**
- **Google Calendar API**

## 3. The consent screen

1. Go to **APIs & Services → OAuth consent screen** (it may be called **Google Auth Platform → Branding**).
2. User type: **External**. App name: `JARVIS`. Use your own email for both email fields. Save.
3. Under **Audience** (or **Test users**), click **Add users** and add your own Gmail address.
   The app stays in "Testing", and only you can use it.

## 4. The client file

1. Go to **APIs & Services → Credentials** (or **Clients**). Click **Create credentials → OAuth client ID**.
2. Application type: **Desktop app**. Name: `JARVIS`. Click **Create**.
3. Click **Download JSON**.
4. Rename the downloaded file to `google-client.json` and put it in the Jarvis `config` folder:
   `<your Jarvis folder>\config\google-client.json`

Git ignores this file. Don't share it.

## 5. Connect

Say **"connect Google"**. Your browser opens Google's sign-in page.
- Pick your account.
- Google warns that the app isn't verified. That's expected for your own testing app.
  Click **Continue**.
- Allow the two read-only permissions.

The page says "JARVIS is connected", and JARVIS says so too. The sign-in is saved in
`data\google-token.bin`, encrypted so only your Windows account can read it.

## On the home server instead

Steps 1 to 4 are the same; the file can stay in Downloads. Then, on the server:

    jarvis connect google ~/Downloads/client_secret_….json

It shows an address to open. In Firefox on the server the rest goes by itself; on another device, paste the address of the last page back.
The sign-in is kept in `/opt/jarvis/data/google.json`, readable by JARVIS's own account only. Delete the downloaded file afterwards.
`jarvis disconnect google` erases it.

## Later

- "Disconnect Google" makes JARVIS forget the sign-in. You can also remove access at
  https://myaccount.google.com/permissions.
- While the app is in Testing, Google expires the sign-in after 7 days. If calendar or email stops
  working, say "connect Google" again. To avoid that, you can **Publish** the app on the consent screen.
  It stays private to you, but Google then shows the unverified-app warning at each new sign-in.
