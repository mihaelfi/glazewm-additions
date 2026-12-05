GlazeWM 3.10.1 offline certificate repair

In the Windows guest, open the transfer DVD in File Explorer and run
Repair-GlazeTrust.cmd. If Windows needs the pinned certificates, type Y
and approve the UAC dialog. When the script says Windows trusts the
signature, run Install.cmd again from the extracted Glaze Desktop bundle.
The repair can also run from the trust folder of a full 1.0.2 bundle.

The repair checks Windows' Authenticode status and the pinned executable
hash before offering to add certificates. It adds missing certificates to
the machine stores with administrator approval and verifies the signature
again. Windows' UAC and Secure Boot settings stay as configured.

Certificate sources
https://support.globalsign.com/ca-certificates/globalsign-root-certificates
https://support.globalsign.com/ca-certificates/intermediate-certificates/code-signing-standard-ev-intermediate-certificates
https://knowledge.digicert.com/general-information/rfc3161-compliant-time-stamp-authority-server
https://knowledge.digicert.com/general-information/digicert-trusted-root-authority-certificates
