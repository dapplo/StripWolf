# Privacy Policy for StripWolf

**Effective Date: June 14, 2026** · **Last updated: December 22, 2026**

This privacy policy governs your use of the software application **StripWolf** ("Application") for mobile and desktop devices. StripWolf is a comic book reader that supports local files and self-hosted server integrations (such as Komga).

## 1. Information Collection and Use
StripWolf is designed with a "local-first" privacy model. 

* **No Personal Data Collection**: We do not collect, harvest, or transmit any personally identifiable information (PII) or usage data to our servers. We do not run any servers for the Application.
* **Local Data Storage**: All library data, reading progress, login credentials for self-hosted servers, and personal reading statistics are stored strictly on your local device. 
* **Self-Hosted Integrations**: If you connect the Application to a self-hosted server (e.g., Komga), your server address and user name are stored locally in the settings. Passwords and API keys are stored in a separate, encrypted file. On Windows the encryption key is protected by Windows for your user account; on other systems the key and the credentials file can only be read by your user account (Android and iOS keep them in the Application's private storage). Connections are made directly between your device and your server; we have no access to this traffic.
* **Cloud Folders**: If you add a cloud or other storage folder, the Application stores a reference to that folder locally so it can import the comics in it again. The files are read through your device's storage provider; we have no access to them.
* **Update Check**: About once a week (and when you check manually) the Application asks GitHub for the latest StripWolf release (`api.github.com/repos/dapplo/StripWolf/releases/latest`). The request contains no personal data, but like any internet request it reveals your IP address to GitHub, whose [privacy statement](https://docs.github.com/site-policy/privacy-policies/github-general-privacy-statement) applies.
* **Text Recognition (optional, desktop only)**: When you switch on "Read the ISBN from the imprint page" in the settings (off by default), the Application downloads the text recognition from its GitHub page (`github.com`); like any internet request this reveals your IP address to GitHub. The pages are read on your computer and never sent anywhere. Switching it off deletes the download.
* **Online Catalogues (optional)**: When you press "Look up details online" for a comic, or switch on the automatic lookup in the settings (off by default), the Application sends the comic's ISBN or UPC to online catalogues to find its title, series and authors: the Deutsche Nationalbibliothek (`services.dnb.de`), the Bibliothèque nationale de France (`catalogue.bnf.fr`), the KB, national library of the Netherlands (`data.bibliotheken.nl`), the Library of Congress (`lx2.loc.gov`, over an unencrypted connection because it offers no other), Open Library (`openlibrary.org`) and, only if you enter your own key, Google Books (`www.googleapis.com`) and Metron (`metron.cloud`). Which ones are asked depends on the comic's number. Only that number, your key for that catalogue and the name and version of the Application are sent, no file names and nothing about you; like any internet request it reveals your IP address to them. Your keys are stored encrypted on your device, like your server passwords.

## 2. In-App Purchases & Payments
The Application offers an optional premium unlock. 
* Payment transactions are processed entirely and securely by Google Play Billing (Google Play Store). 
* We do not collect, process, or store your payment details (such as credit card numbers or billing addresses).

## 3. Data Backups
If you enable Android Auto Backup on your device, a copy of the Application's settings (server addresses, user names and preferences) may be backed up to your personal Google Drive account. Passwords, API keys and your keys for online catalogues are only included when the backup is end-to-end encrypted (this requires a screen lock on your device) or when you transfer your data directly from one phone to another; otherwise you need to enter them again after restoring to a new device. This backup data is encrypted and subject to Google's standard backup terms and privacy policies.

## 4. Crash Logs & Issue Reporting
If you choose to submit a bug report via the "Report an Issue" button, the Application pre-populates a template containing:
* Your Operating System type and version (e.g. Android 13, Windows 10)
* The version of StripWolf you are running
No personal files, browsing history, or private data are attached. You will have full visibility of the report text before submitting it to our public GitHub issue tracker.

## 5. Contact Us
If you have any questions regarding privacy while using the Application, please contact us via the GitHub project repository:
https://github.com/dapplo/StripWolf
