import concurrent.futures
import email
import email.header
import email.utils
import imaplib
import json
import os
import random
import re
import string
import time
from pathlib import Path
from typing import Any, Dict, List, Optional

import psycopg2
import requests
import urllib3
from robot.api.deco import keyword, library

urllib3.disable_warnings(urllib3.exceptions.InsecureRequestWarning)
# Windows PostgreSQL installer sets CURL_CA_BUNDLE, which overrides RequestsLibrary verify=False on localhost dev certs.
os.environ.pop("CURL_CA_BUNDLE", None)
os.environ.pop("REQUESTS_CA_BUNDLE", None)

USER_SECRETS_ID = "95b0a923-6aac-436d-961b-543780d3876e"
SUPABASE_LOCAL_SECRETS = Path(r"C:\Users\USER\AppData\Local\SupabaseLocal\data\secrets.json")


def _load_api_user_secrets() -> Dict[str, Any]:
    appdata = os.environ.get("APPDATA", "")
    path = Path(appdata) / "Microsoft" / "UserSecrets" / USER_SECRETS_ID / "secrets.json"
    if not path.exists():
        raise FileNotFoundError(f"ACST.Api user-secrets file not found at {path}")
    return json.loads(path.read_text(encoding="utf-8-sig"))


def _load_local_pg_password() -> str:
    if not SUPABASE_LOCAL_SECRETS.exists():
        raise FileNotFoundError(f"SupabaseLocal secrets not found at {SUPABASE_LOCAL_SECRETS}")
    data = json.loads(SUPABASE_LOCAL_SECRETS.read_text(encoding="utf-8-sig"))
    return data["DatabasePassword"]


def _decode_mime_header(value: Optional[str]) -> str:
    if not value:
        return ""
    parts = email.header.decode_header(value)
    decoded = []
    for text, charset in parts:
        if isinstance(text, bytes):
            decoded.append(text.decode(charset or "utf-8", errors="replace"))
        else:
            decoded.append(text)
    return "".join(decoded)


def _extract_email_body(msg: email.message.Message) -> str:
    if msg.is_multipart():
        chunks = []
        for part in msg.walk():
            ctype = part.get_content_type()
            if ctype in ("text/plain", "text/html"):
                payload = part.get_payload(decode=True)
                if payload:
                    chunks.append(payload.decode(part.get_content_charset() or "utf-8", errors="replace"))
        return "\n".join(chunks)
    payload = msg.get_payload(decode=True)
    if payload:
        return payload.decode(msg.get_content_charset() or "utf-8", errors="replace")
    return str(msg.get_payload() or "")


@library(scope="GLOBAL")
class ChrononTestHelpers:
    """Custom Robot Framework keywords for Chronon E2E and local security validation."""

    @keyword("Current Epoch Seconds")
    def current_epoch_seconds(self) -> float:
        return time.time()

    @keyword("Generate Unique Plus Email")
    def generate_unique_plus_email(self, prefix: str = "e2e") -> str:
        secrets = _load_api_user_secrets()
        base_email = secrets.get("Email:Username") or secrets.get("Email:FromAddress")
        if not base_email or "@" not in base_email:
            raise RuntimeError("Email:Username is not configured in ACST.Api dotnet user-secrets.")
        local_part, domain = base_email.split("@", 1)
        local_part = local_part.split("+", 1)[0]
        suffix = f"{int(time.time())}{''.join(random.choices(string.ascii_lowercase + string.digits, k=4))}"
        return f"{local_part}+chronon.{prefix}.{suffix}@{domain}"

    @keyword("Fetch Latest Otp From Gmail")
    def fetch_latest_otp_from_gmail(
        self,
        recipient_email: str,
        subject_contains: str,
        timeout_sec: int = 60,
        min_timestamp: float = 0.0,
    ) -> str:
        secrets = _load_api_user_secrets()
        username = secrets.get("Email:Username")
        password = secrets.get("Email:Password")
        if not username or not password:
            raise RuntimeError("Email:Username and Email:Password must be configured in ACST.Api user-secrets.")

        deadline = time.time() + float(timeout_sec)
        target_recipient = recipient_email.strip().lower()
        target_subject = subject_contains.strip().lower()
        cutoff = float(min_timestamp) - 30.0 if float(min_timestamp) > 0 else 0.0

        last_err = None
        while time.time() < deadline:
            try:
                with imaplib.IMAP4_SSL("imap.gmail.com", 993) as imap:
                    imap.login(username, password)
                    for folder in ("INBOX", '"[Gmail]/All Mail"'):
                        status, _ = imap.select(folder, readonly=True)
                        if status != "OK":
                            continue
                        status, data = imap.search(None, "ALL")
                        if status != "OK" or not data or not data[0]:
                            continue
                        msg_ids = data[0].split()[-20:]
                        for msg_id in reversed(msg_ids):
                            f_status, msg_data = imap.fetch(msg_id, "(RFC822)")
                            if f_status != "OK" or not msg_data or not isinstance(msg_data[0], tuple):
                                continue
                            msg = email.message_from_bytes(msg_data[0][1])
                            to_header = _decode_mime_header(msg.get("To", "")).lower()
                            delivered_to = _decode_mime_header(msg.get("Delivered-To", "")).lower()
                            subj = _decode_mime_header(msg.get("Subject", "")).lower()

                            if target_recipient not in to_header and target_recipient not in delivered_to:
                                continue
                            if target_subject and target_subject not in subj:
                                continue

                            date_hdr = msg.get("Date")
                            if date_hdr and cutoff > 0:
                                try:
                                    parsed_dt = email.utils.parsedate_to_datetime(date_hdr)
                                    if parsed_dt.timestamp() < cutoff:
                                        continue
                                except Exception:
                                    pass

                            body = _extract_email_body(msg)
                            match = re.search(r"\b(\d{6})\b", body)
                            if match:
                                return match.group(1)
            except Exception as exc:
                last_err = exc
            time.sleep(3)

        raise TimeoutError(
            f"Timed out after {timeout_sec}s waiting for OTP email to '{recipient_email}' "
            f"with subject containing '{subject_contains}'. Last error: {last_err}"
        )

    @keyword("Get User State From Local Db")
    def get_user_state_from_local_db(self, email_address: str) -> Optional[Dict[str, Any]]:
        conn = psycopg2.connect(
            host="127.0.0.1",
            port=54322,
            dbname="postgres",
            user="postgres",
            password=_load_local_pg_password(),
        )
        try:
            with conn.cursor() as cur:
                cur.execute(
                    'SELECT "UserId", "Email", "IsEmailVerified", "DeleteFlag", "RoleId" '
                    'FROM public."TblUser" WHERE lower("Email") = lower(%s) ORDER BY "UserId" DESC LIMIT 1;',
                    (email_address.strip(),),
                )
                row = cur.fetchone()
                if not row:
                    return None
                return {
                    "userId": row[0],
                    "email": row[1],
                    "isEmailVerified": row[2],
                    "deleteFlag": row[3],
                    "roleId": row[4],
                }
        finally:
            conn.close()

    @keyword("Count Active Rows For User In Local Db")
    def count_active_rows_for_user_in_local_db(self, user_id: int) -> Dict[str, int]:
        conn = psycopg2.connect(
            host="127.0.0.1",
            port=54322,
            dbname="postgres",
            user="postgres",
            password=_load_local_pg_password(),
        )
        try:
            with conn.cursor() as cur:
                counts: Dict[str, int] = {}
                for key, sql in (
                    ("semesters", 'SELECT count(*) FROM public."TblSemester" WHERE "UserId" = %s AND NOT "IsDeleted";'),
                    ("modules", 'SELECT count(*) FROM public."TblModule" WHERE "UserId" = %s AND NOT "IsDeleted";'),
                    ("schedules", 'SELECT count(*) FROM public."TblRecurringSchedule" WHERE "UserId" = %s AND NOT "IsDeleted";'),
                    ("sessions", 'SELECT count(*) FROM public."TblSession" WHERE "UserId" = %s AND NOT "IsDeleted";'),
                    ("activeTokens", 'SELECT count(*) FROM public."TblUserToken" WHERE "UserId" = %s AND "IsRevoked" IS NOT TRUE AND "DeleteFlag" IS NOT TRUE;'),
                ):
                    cur.execute(sql, (int(user_id),))
                    counts[key] = int(cur.fetchone()[0])
                return counts
        finally:
            conn.close()

    @keyword("Cleanup E2e Users From Local Db")
    def cleanup_e2e_users_from_local_db(self, email_like: str = "%+chronon.%") -> int:
        conn = psycopg2.connect(
            host="127.0.0.1",
            port=54322,
            dbname="postgres",
            user="postgres",
            password=_load_local_pg_password(),
        )
        try:
            with conn:
                with conn.cursor() as cur:
                    cur.execute(
                        'SELECT "UserId" FROM public."TblUser" WHERE "Email" ILIKE %s;',
                        (email_like,),
                    )
                    user_ids = [r[0] for r in cur.fetchall()]
                    if not user_ids:
                        return 0
                    cur.execute('DELETE FROM public."TblOtpCode" WHERE "UserId" = ANY(%s);', (user_ids,))
                    cur.execute('DELETE FROM public."TblUserToken" WHERE "UserId" = ANY(%s);', (user_ids,))
                    cur.execute('DELETE FROM public."TblSession" WHERE "UserId" = ANY(%s);', (user_ids,))
                    cur.execute('DELETE FROM public."TblRecurringSchedule" WHERE "UserId" = ANY(%s);', (user_ids,))
                    cur.execute('DELETE FROM public."TblModule" WHERE "UserId" = ANY(%s);', (user_ids,))
                    cur.execute('DELETE FROM public."TblSemester" WHERE "UserId" = ANY(%s);', (user_ids,))
                    cur.execute('DELETE FROM public."TblUser" WHERE "UserId" = ANY(%s);', (user_ids,))
                    return len(user_ids)
        finally:
            conn.close()

    @keyword("Get Session Status On Date From Local Db")
    def get_session_status_on_date_from_local_db(self, user_id: int, session_date: str) -> Optional[str]:
        conn = psycopg2.connect(
            host="127.0.0.1",
            port=54322,
            dbname="postgres",
            user="postgres",
            password=_load_local_pg_password(),
        )
        try:
            with conn.cursor() as cur:
                cur.execute(
                    'SELECT "Status" FROM public."TblSession" '
                    'WHERE "UserId" = %s AND "SessionDate" = %s::date AND NOT "IsDeleted" LIMIT 1;',
                    (int(user_id), session_date),
                )
                row = cur.fetchone()
                return row[0] if row else None
        finally:
            conn.close()

    @keyword("Get Magic Link Token From Local Db")
    def get_magic_link_token_from_local_db(self, session_id: int) -> str:
        conn = psycopg2.connect(
            host="127.0.0.1",
            port=54322,
            dbname="postgres",
            user="postgres",
            password=_load_local_pg_password(),
        )
        try:
            with conn.cursor() as cur:
                cur.execute(
                    'SELECT "MagicLinkToken"::text FROM public."TblSession" WHERE "Id" = %s;',
                    (int(session_id),),
                )
                row = cur.fetchone()
                if not row:
                    raise RuntimeError(f"Session {session_id} not found in local DB.")
                return row[0]
        finally:
            conn.close()

    @keyword("Send Concurrent Post Requests")
    def send_concurrent_post_requests(
        self,
        url: str,
        payloads: List[Dict[str, Any]],
        headers: Optional[Dict[str, str]] = None,
    ) -> List[Dict[str, Any]]:
        req_headers = headers or {"Content-Type": "application/json"}

        def _do_post(payload: Dict[str, Any]) -> Dict[str, Any]:
            resp = requests.post(url, json=payload, headers=req_headers, verify=False, timeout=30)
            try:
                body = resp.json()
            except Exception:
                body = resp.text
            return {"status": resp.status_code, "body": body}

        with concurrent.futures.ThreadPoolExecutor(max_workers=len(payloads)) as pool:
            futures = [pool.submit(_do_post, p) for p in payloads]
            return [f.result() for f in futures]
