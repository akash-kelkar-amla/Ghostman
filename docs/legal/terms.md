# Ghostman Hosted Service Terms of Service

*Effective Date: November 19, 2026*

Welcome to Ghostman. These Terms of Service ("Terms") govern your access to and use of the Ghostman cloud synchronization and collaboration service ("Hosted Service"), provided as part of the Ghostman developer platform.

By creating an account, signing in via an OpenID Connect (OIDC) identity provider, or using the Hosted Service, you agree to be bound by these Terms. If you do not agree, do not access or use the Hosted Service.

---

## 1. Overview and Local-First Architecture

Ghostman is built on a **local-first philosophy**:
- **Primary Source of Truth**: Your primary working store resides locally on your device (`data.json`). You can always create, edit, save, and execute API requests completely offline without connecting to the Hosted Service.
- **Hosted Sync Role**: The Hosted Service facilitates multi-device synchronization and team collaboration by maintaining cloud-synchronized replicas of your shared collections, folders, and request definitions.
- **Zero-Knowledge Secrets**: Secret variables, authorization tokens marked confidential, and cryptographic device keys are strictly local and are never transmitted to or stored on the Hosted Service.

---

## 2. Free Tier, Quotas, and Resource Limits

To ensure fair resource allocation, operational stability, and protection against resource exhaustion (ADR 0050), the Hosted Service enforces the following operational caps:

- **Per-Request Payload Limit**: 1 MB maximum payload per request or folder definition (`MaxRequestBytes`).
- **Per-Collection Storage Limit**: 100 MB cumulative stored payload per collection (`MaxCollectionBytes`).
- **Per-Store/Account Storage Limit**: 10 GB total cumulative storage across all collections owned by an account (`MaxStoreBytes`).
- **Rate Limiting**: API operations are throttled on fixed/sliding windows (e.g., 100 requests per minute per user identity/bearer subject). Clients exceeding rate limits receive HTTP status `429 Too Many Requests` along with a standard `Retry-After` header.

Attempts to circumvent storage caps or rate limit controls may result in temporary or permanent suspension of service access.

---

## 3. Acceptable Use and Abuse Rules

You agree to use the Hosted Service solely for lawful API development, testing, and team collaboration. You must not:

1. **Abuse or Interfere**: Disrupt, degrade, overload, or attempt to disable the Hosted Service infrastructure, network connections, or database instances (including rapid unthrottled request storms or denial-of-service attempts).
2. **Distribute Harmful Content**: Store, transmit, or share malicious payloads, exploits, malware, spyware, phishing assets, or unlawful material through synchronized request bodies or metadata.
3. **Bypass Access Controls**: Attempt to bypass rate limiters, storage quotas, authentication gates, signature verifications, or multi-tenant scope isolation boundaries.
4. **Infringe Rights**: Upload or sync content that infringes upon the intellectual property, privacy, or proprietary rights of third parties.
5. **Unauthorized Vulnerability Testing**: Conduct intrusive penetration testing or fuzzing against production infrastructure without prior written authorization from the Ghostman team.

Violations of this Acceptable Use Policy may result in immediate account termination, deletion of infringing scopes, and blocking of offending identity tokens.

---

## 4. Account Ownership, Export, and Erasure

### 4.1 Account Registration
Accounts are authenticated via supported OpenID Connect (OIDC) providers (e.g., Google, GitHub). You are responsible for safeguarding your credentials with your identity provider and for all activity occurring under your authenticated session.

### 4.2 Data Portability (Export)
You maintain full ownership of all collections, folders, and requests that you create. You may export your entire cloud-stored data set at any time in structured JSON format via the client interface or directly via `GET /v1/account/export` (ADR 0052).

### 4.3 Self-Service Account Deletion (GDPR Right to Erasure)
You have the right to permanently delete your account and associated personal data at any time via `DELETE /v1/account`:
- **Single-User Collections**: All collections owned exclusively by you, along with their folders, requests, revision histories, and sync receipts, are permanently destroyed.
- **Multi-Member Shared Collections**: To prevent disruption to collaborative workflows, if you delete an account that owns a shared collection with other team members, ownership is automatically transferred to an active editor of that collection (ADR 0052). If no editors remain, the orphaned collection is permanently deleted.
- **Identity Removal**: Your user record, active sessions, and unaccepted invitations are permanently purged.

---

## 5. Service Availability, Maintenance, and Emergency Controls

1. **Maintenance and Upgrades**: We continuously improve the Hosted Service. Maintenance windows and software updates may occasionally cause brief service pauses.
2. **Emergency Kill Switch**: In the event of critical protocol bugs, zero-day vulnerabilities, or data integrity anomalies, operators may activate the server kill switch (ADR 0051), returning HTTP `503 Service Unavailable` with `X-Ghostman-KillSwitch: true`. During kill switch activation, cloud synchronization is safely paused, while local client editing and execution remain fully operational.
3. **Client Version Support**: When protocol or security updates require updated client logic, older client versions may be required to upgrade via HTTP `426 Upgrade Required` (`X-Ghostman-Upgrade-Required: true`).

---

## 6. Disclaimer of Warranties and Limitation of Liability

- **"As-Is" Provision**: The Hosted Service is provided on an "as is" and "as available" basis without warranties of any kind, whether express, implied, statutory, or otherwise, including implied warranties of merchantability, fitness for a particular purpose, or non-infringement.
- **User Backup Responsibility**: While the Hosted Service performs automated continuous backups and regular disaster recovery drills, you are solely responsible for maintaining current local backups of your critical collections and environment configurations.
- **Limitation of Liability**: To the maximum extent permitted by applicable law, in no event shall Ghostman, its maintainers, or contributors be liable for any indirect, incidental, special, consequential, or punitive damages, or loss of profits, data, use, or goodwill arising out of or related to your use of or inability to use the Hosted Service.

---

## 7. Modifications to Terms

We may update these Terms from time to time. Any material changes will be communicated via notice within the Ghostman client or repository release notes. Continued use of the Hosted Service following such notice constitutes acceptance of the modified Terms.

---

## 8. Contact

For inquiries regarding these Terms or reporting abuse, please contact the Ghostman open source project maintainers or file an issue in the official project repository.
