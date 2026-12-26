# API Setup

No credentials are required for demo mode.

## Google OAuth
Register the application, enable relevant Google APIs, configure redirect URIs, and store client secrets using environment variables or user secrets. Separate application login scopes from YouTube authorization scopes.

## Instagram
Create a Meta app, complete professional account permissions and review, use Instagram Login for Business only with eligible accounts, and verify current Graph API versions and insights availability.

## YouTube
1. In Google Cloud Console, select or create a project and enable **YouTube
   Data API v3**.
2. Configure the OAuth consent screen. While the app is in Testing, add the
   Google account you will connect as a test user.
3. Create an OAuth client with application type **Web application**. Add this
   exact authorized redirect URI:
   `http://localhost:5078/api/providers/youtube/callback`.
4. Store the client ID and secret in the local .NET User Secrets store (not in
   `.env`, source control, or chat):

   ```powershell
   dotnet user-secrets set "Authentication:Google:ClientId" "<client-id>" --project backend\src\CreatorPulse.API
   dotnet user-secrets set "Authentication:Google:ClientSecret" "<client-secret>" --project backend\src\CreatorPulse.API
   ```

5. Restart the backend and sign in to your personal CreatorPulse workspace.
   Open **Connected Accounts → Connect YouTube with Google**. Google asks
   which Google account to authorize; CreatorPulse never needs your Google
   password.

The connection requests `youtube.readonly`, lists every page of channels
available to the authorized Google account, and reads channel subscriber
counts and thumbnails. Repeat the Google account chooser to connect channels
from other Google accounts to the same CreatorPulse workspace.

The shared demo workspace cannot store live accounts. Refresh tokens are
encrypted using ASP.NET Core Data Protection; persist and protect the Data
Protection key ring before deploying. YouTube video analytics and content
synchronization are not implemented yet. Test the OAuth consent screen and
verification requirements for your Google project.

## Gemini
Use the official supported Google SDK and never send credentials or sensitive identifiers. Verify provider data-processing terms before transmitting platform content.
