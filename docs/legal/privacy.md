# Ghostman Hosted Service Privacy Policy

*Effective Date: January 2, 2027*

This Privacy Policy describes how Ghostman ("we", "us", or "our") collects, uses, stores, and protects personal data when you use the Ghostman cloud synchronization service ("Hosted Service"), as well as your rights under data protection laws, including the European Union General Data Protection Regulation (GDPR) and the California Consumer Privacy Act / California Privacy Rights Act (CCPA/CPRA).

---

## 1. Our Core Privacy Principles

Ghostman is designed from the ground up as a **local-first, privacy-by-default developer tool**:

1. **Local Storage is the Primary Store**: Your API requests, environments, history, and workspace configurations reside on your local machine (`data.json`). Offline use does not transmit any information to our servers.
2. **Zero-Knowledge Secrets Architecture**: Environment secrets, private keys, authorization tokens marked confidential, and cryptographic device keys are encrypted on your local device and **never leave your machine**. They are never transmitted over the wire or stored in cloud databases (ADR 0031).
3. **Data Minimization**: We only collect the minimal data necessary to provide cloud synchronization and team collaboration.
4. **No Tracking, Advertising, or Analytics Pixels**: We do not sell personal data, do not profile user behavior, and do not embed third-party tracking scripts or advertising SDKs.

---

## 2. Information We Collect

When you choose to enable cloud synchronization and sign in to the Hosted Service, we process the following categories of data:

### 2.1 Account and Identity Information
- **Federated Identity Data**: When signing in through an OpenID Connect (OIDC) identity provider (e.g. Google, GitHub), we receive and store your email address, unique subject identifier (`sub`), issuer URL (`iss`), and optional display name.
- **Session Metadata**: Device session identifiers and token lifetimes used strictly to authenticate and validate your active client connections (ADR 0034).

### 2.2 Synchronized Collection Data
- **API Definitions**: Collections, folder hierarchies, and request configurations (HTTP methods, URLs, public headers, parameters, and request payloads) that you explicitly configure for cloud synchronization.
- **Collaboration Metadata**: Membership roles (owner, editor, viewer), invitation statuses, and sync revision sequence numbers.

### 2.3 Operational and Audit Logs
- **Audit Records**: For security and compliance, an append-only audit log records administrative events, including account sign-ins, invitations sent/accepted/declined, membership adjustments, and collection creations/deletions (ADR 0050).
- **Zero-Body Operational Logging**: Our web application and load balancer logs strictly record standard operational telemetry (request timestamps, HTTP status codes, latencies, and sanitized route endpoints). **Payload bodies, authorization headers, and query secrets are never logged.**

---

## 3. Information We Never Collect (Secrets Kept Strictly Local)

In accordance with Ghostman architectural guarantees:
- **Secret Variables**: Values stored in secret variable vaults or marked with secret visibility are retained solely on your local device in encrypted form.
- **Client Encryption Keys**: Device keys generated to secure local data (`device.key`) are stored in platform credential stores (Windows DPAPI, macOS Keychain, Linux Secret Service) and never transmitted to our servers.
- **Local-Only Collections**: Any collection not explicitly shared or linked to cloud sync remains strictly local to your workstation.

---

## 4. Data Hosting and Residency

- **Hosting Regions**: The Hosted Service API runs on Microsoft Azure in India South Central (`indiasouthcentral`). Its database is hosted by Neon on Amazon Web Services in Singapore (`ap-southeast-1`) (ADR 0070, ADR 0099).
- **Data Sovereignty**: All synchronized collection data, member identities, and audit records are stored in the PostgreSQL database in Singapore and pass through the API in India when you sync. The operator also keeps backup copies outside these providers, used only to restore the service.

---

## 5. Data Retention, Portability, and Deletion (Your Rights)

Under the GDPR (Articles 15, 17, and 20) and applicable privacy regulations, you have full sovereignty over your data:

### 5.1 Right to Data Portability (Export)
You may export all collections, folders, and request definitions owned by your account at any time in standard machine-readable JSON format:
- Via the Ghostman client UI under Account Settings.
- Programmatically via `GET /v1/account/export` (ADR 0052).

### 5.2 Right to Erasure / Hard Delete ("Right to be Forgotten")
You may permanently delete your account and associated personal data directly from the client interface or by invoking `DELETE /v1/account`:
- **Immediate Hard Deletion**: Your user identity record in `users`, pending invitations, and active sessions are permanently expunged.
- **Orphan Scope Deletion**: Collections owned exclusively by you are immediately and permanently removed along with all request items, folders, revision history, and push receipts.
- **Collaborative Ownership Transfer**: If you own a shared collection with other active team members, ownership is automatically transferred to an active editor (ADR 0052) so ongoing team operations are not abruptly terminated. If no active editor exists, the collection is deleted.
- **Audit Confirmation**: An immutable audit entry (`account_delete`) records that the account was purged, preserving compliance verification without retaining the underlying personal data.

---

## 6. Third-Party Subprocessors

We rely only on essential infrastructure subprocessors to operate the service:
- **API Hosting**: Microsoft Azure (`indiasouthcentral`), running the App Service that handles sync requests.
- **Database Hosting**: Neon, on Amazon Web Services in Singapore (`ap-southeast-1`), storing our PostgreSQL database.
- **Identity Providers (OIDC Brokers)**: Your chosen identity provider (e.g., Google Identity, GitHub OAuth) to verify identity claims. We do not share your synchronized data with these identity providers.

We do not share, sell, or rent your data to any third-party brokers, advertisers, or analytics vendors.

---

## 7. Security Safeguards

We implement industry-standard technical and organizational security measures to protect your information:
- **Encryption in Transit**: All traffic to and from the Hosted Service is strictly enforced over TLS 1.3 (HTTPS).
- **Encryption at Rest**: The database and the history its provider keeps are encrypted at rest using AES-256 encryption keys.
- **Tenant Isolation**: Shared stores enforce strict scope-based authorization checks, ensuring that only authenticated members with appropriate roles can read or write collection data.
- **Emergency Protection (Kill Switch)**: Operational controls allow immediate suspension of synchronization in the event of anomalies, protecting client data integrity (ADR 0051).

---

## 8. Updates to this Privacy Policy

We may update this Privacy Policy from time to time to reflect operational, legal, or regulatory changes. Any material updates will be communicated through the Ghostman application or project repository.

---

## 9. Contact Us

If you have questions, concerns, or requests regarding this Privacy Policy or your personal data rights, please contact our data protection team:
- **Email**: privacy@ghostman.dev
- **Repository**: Open an issue or discussion on the official Ghostman project repository.
