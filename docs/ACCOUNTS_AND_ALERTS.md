# What only Salem can set up

Nothing here is secret except the `.p8` key. Nothing goes into the repository.

## Google and Google Workspace (free)

1. console.cloud.google.com: a project, with the **Gmail API** and the **Google Calendar API** turned on.
2. Google Auth Platform: External; add your addresses as test users, then **Publish app** (otherwise each sign-in ends after 7 days). Google warns that it isn't verified: it's yours.
3. Clients: create one of the type **iOS**, bundle ID `com.salemabdullah.jarvis`.
4. In the app: Settings, Accounts, Google: paste the client ID. Then "Google or Google Workspace" for each account.

## Hotmail, Outlook.com, Microsoft 365, university (free registration, Azure account needed)

1. entra.microsoft.com, App registrations, New: accounts in any organization **and** personal Microsoft accounts.
2. Authentication, Add a platform, iOS: bundle ID `com.salemabdullah.jarvis` (the redirect becomes `msauth.com.salemabdullah.jarvis://auth`). Allow public client flows.
3. In the app: Settings, Accounts, Microsoft: paste the Application (client) ID. Then sign in with each account.

An Oregon State account signs in the same way. If Microsoft says that an administrator has to approve it, that's OSU's decision: ask the OSU Service Desk for consent to your app.

## Canvas beyond the calendar feed

Course details, grades, announcements and whether something was handed in are only in Canvas's API. It needs an access token (Canvas, Account, Settings, Approved Integrations, New Access Token), if OSU lets students make one. Not built until there is one.

## Instant alerts from Apple

A sideloaded app gets them only when **both** are true:

1. It's signed with a provisioning profile that has **Push Notifications**: an App ID `com.salemabdullah.jarvis` (exact, not a wildcard) in **your own** paid Apple Developer account, with Push turned on, and that profile and certificate in eSign.
   With a bought or shared certificate it can't work: the key below has to come from the same team.
2. Server 2 has a key: developer.apple.com, Keys, new, Apple Push Notifications service. Copy the `.p8` file to Server 2, then:

```
sudo install -m 600 -o jarvis -g jarvis AuthKey_XXXXXXXXXX.p8 /opt/jarvis/data/push/apns.p8
```
```
echo '{"key_id":"XXXXXXXXXX","team_id":"YYYYYYYYYY"}' | sudo install -m 600 -o jarvis -g jarvis /dev/stdin /opt/jarvis/data/push/apns.json
```

The app then shows "Working" under Notifications, settings, and the old Jarvis Alerts page can go. Until then keep it: it's what rings when a server fails.

Home Screen widgets and Live Activities need a second App ID (`com.salemabdullah.jarvis.widgets`), an App Group and profiles for both, from the same account.

## The VIZIO TV

Server 2 has to be on the same network as the TV. In the app: Devices, TV remote, VIZIO TV, Pair; give the address the TV shows under Settings, Network, then the four numbers on its screen.
