# Configuration Setup

This project uses template files for configuration to avoid committing sensitive data to Git.

## Initial Setup

1. Copy the template files to create your local configuration:

```bash
# For Tobiso.Web.App
cp Tobiso.Web.App/appsettings.template.json Tobiso.Web.App/appsettings.json
cp Tobiso.Web.App/appsettings.Development.template.json Tobiso.Web.App/appsettings.Development.json

# For Tobiso.Web.App.Admin
cp Tobiso.Web.App.Admin/appsettings.template.json Tobiso.Web.App.Admin/appsettings.json
cp Tobiso.Web.App.Admin/appsettings.Development.template.json Tobiso.Web.App.Admin/appsettings.Development.json
```

2. Update the configuration values in your copied files:

Replace the following placeholders with your actual values:

- `YOUR_SERVER` - Database server address
- `YOUR_USER` - Database username
- `YOUR_PASSWORD` - Database password
- `YOUR_DATABASE` - Database name
- `YOUR_USERNAME` - Basic auth username
- `YOUR_USER_ID` - User ID (GUID format)
- `https://www.yourdomain.com` - Your production domain
- Log file paths as needed

## Important Notes

- The actual `appsettings.json` and `appsettings.Development.json` files are ignored by Git
- Never commit files containing real passwords or connection strings
- Always use the template files as a reference for the expected structure
- Template files should be kept up to date when configuration structure changes

## Configuration Structure

### ConnectionStrings
- `DefaultConnection`: Entity Framework database connection string

### Auth.Basic
Used by `Tobiso.Web.App`, `Tobiso.Web.App.Admin` (admin login) and `Tobiso.Web.Files` (uploads).
- `Username`: Basic authentication username
- `PasswordHash`: PBKDF2 hash of the password (**required outside Development**)
- `Password`: plaintext password — honoured **only in Development**, and only when `PasswordHash` is empty
- `UserId`: User identifier (GUID)

Generate a `PasswordHash` (prompts for the password, prints the hash; format `PBKDF2:<iterations>:<salt>:<hash>`):

```bash
python3 -c "import getpass,os,hashlib,base64;p=getpass.getpass().encode();s=os.urandom(16);print('PBKDF2:600000:'+base64.b64encode(s).decode()+':'+base64.b64encode(hashlib.pbkdf2_hmac('sha256',p,s,600000,32)).decode())"
```

Repeated failed logins lock out the client (IPv4 address or IPv6 /64) for 15 minutes after 10 failures, and all admin logins for up to an hour after 200 failures in total (distributed guessing). The lockout is per process.

The Admin app's `Files:BasicAuth:Password` stays plaintext — it is the *client* credential the admin sends to `Tobiso.Web.Files`, which verifies it against its own `Auth:Basic:PasswordHash`.

### Api
- `BaseAddress`: Base URL for API calls

### App (Tobiso.Web.App)
- `PublicBaseUrl`: The site's public URL, used to build the links in verification and password-reset emails. Always taken from config, never from the request, so a forged `Host` header can't redirect those links.

### Email (Tobiso.Web.App)
Required for registration and password reset - new accounts must confirm their email before they can sign in.
- `SmtpHost`, `SmtpPort` (default 587), `SmtpUser`, `SmtpPass`: SMTP server (any provider: Seznam, Gmail app password, Brevo, …)
- `From`: sender address, e.g. `Tobiso <noreply@yourdomain.com>`
- `EnableSsl`: `true` (STARTTLS) unless your server needs otherwise
- In Development, if `SmtpHost` is empty, emails (with their links) are written to the log instead. In any other environment a missing SMTP config makes registration and reset fail with an error rather than logging live links.

### Auth.Jwt
- `Secret`: at least 32 characters; also signs the email links
- `ExpiryHours`: admin session lifetime (keep it short, e.g. 12). Student sessions last 30 days and can be revoked.

### Logging & Serilog
- Standard ASP.NET Core logging configuration
- File logging with daily rotation