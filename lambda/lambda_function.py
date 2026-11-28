"""
Le Pelican Club — Lambda « horaire des baies »

Rôle : tenir à jour, pour chaque baie, la liste des réservations confirmées.
Les PC des baies lisent cette liste et se déverrouillent tout seuls pendant une réservation.
Aucun code d'accès : l'accès à la salle est géré séparément par la cliente.

  Optix ──webhook──▶ cette Lambda ──▶ S3 : stations/baie-3.json
  PC baie 3 ──GET ?station=baie-3&key=…──▶ cette Lambda ──▶ réservations à venir

Événements Optix gérés :
  - new_member_booking       : réservation sans rien à payer (forfait, crédits) ou déjà payée
                               → ajoutée tout de suite ; sinon on attend invoice_paid
  - invoice_paid             : la réservation liée à la facture est ajoutée
  - member_booking_updated   : heures ou baie modifiées → mises à jour
  - member_booking_cancelled : réservation retirée
  - app_install              : sauvegarde le jeton d'API d'Optix (optionnel)

Optix coupe la connexion après 2 secondes. La Lambda répond donc tout de suite « ok »,
puis se rappelle elle-même en arrière-plan pour faire le vrai travail.

Aucune dépendance externe : Python 3.12 + boto3 (déjà inclus dans Lambda).
"""

import base64
import hashlib
import hmac
import json
import logging
import os
import re
import time
import unicodedata
import urllib.parse
import urllib.request
from datetime import datetime, timezone

import boto3
from botocore.exceptions import ClientError, ParamValidationError

log = logging.getLogger()
log.setLevel(logging.INFO)

# ─────────────────────────────────────────────────────────────────────────────
# Configuration (variables d'environnement de la Lambda)
# ─────────────────────────────────────────────────────────────────────────────

BUCKET = os.environ.get("BUCKET", "")
OPTIX_CLIENT_ID = os.environ.get("OPTIX_CLIENT_ID", "")
OPTIX_CLIENT_SECRET = os.environ.get("OPTIX_CLIENT_SECRET", "")
OPTIX_API_TOKEN = os.environ.get("OPTIX_API_TOKEN", "")          # jeton d'organisation (finit par « o »)
OPTIX_API_URL = os.environ.get("OPTIX_API_URL", "https://api.optixapp.com/graphql")
PC_READ_KEY = os.environ.get("PC_READ_KEY", "")                  # clé que les PC envoient pour lire l'horaire
# Optionnel : forcer le nom de fichier d'une ressource, ex. {"1234": "baie-1", "1235": "baie-2"}
BAY_MAP = json.loads(os.environ.get("BAY_MAP", "{}") or "{}")
NEW_BOOKING_WAIT_SEC = int(os.environ.get("NEW_BOOKING_WAIT_SEC", "20"))  # laisse à Optix le temps de créer la facture

STATIONS_PREFIX = "stations/"
TOKEN_KEY = "config/optix-token.json"
KEEP_PAST_SESSIONS_SEC = 24 * 3600     # sessions terminées gardées 24 h dans le fichier, puis retirées
PC_HORIZON_SEC = 48 * 3600             # les PC reçoivent les réservations des prochaines 48 h
HANDLED_EVENTS = {"new_member_booking", "invoice_paid", "member_booking_cancelled", "member_booking_updated"}

# ─────────────────────────────────────────────────────────────────────────────
# Requêtes GraphQL Optix (validées dans l'explorateur d'API d'Optix)
# ─────────────────────────────────────────────────────────────────────────────

BOOKING_FIELDS = """
  booking_id
  start_timestamp
  end_timestamp
  resource { resource_id name }
  user { user_id name }
  invoices { invoice_id is_paid }
"""

Q_UPCOMING_BOOKINGS = """
query UpcomingBookings($from: Int!) {
  bookings(start_timestamp_from: $from, limit: 500) {
    data { %s }
  }
}
""" % BOOKING_FIELDS

Q_BOOKING = """
query OneBooking($id: ID!) {
  booking(booking_id: $id) { %s }
}
""" % BOOKING_FIELDS

# ─────────────────────────────────────────────────────────────────────────────
# Point d'entrée
# ─────────────────────────────────────────────────────────────────────────────

_s3 = None
_lambda = None


def s3():
    global _s3
    if _s3 is None:
        _s3 = boto3.client("s3")
    return _s3


def lambda_client():
    global _lambda
    if _lambda is None:
        _lambda = boto3.client("lambda")
    return _lambda


def lambda_handler(event, context):
    # 1. Travail en arrière-plan : appelé par la Lambda elle-même.
    if isinstance(event, dict) and "pelican_job" in event:
        process_job(event["pelican_job"])
        return {"ok": True}

    # 2. Un PC de baie demande son horaire (requête GET avec ?station=…&key=…).
    method = ((event.get("requestContext") or {}).get("http") or {}).get("method", "")
    query = event.get("queryStringParameters") or {}
    if method == "GET" and "station" in query:
        return pc_schedule(query)

    # 3. Webhook d'Optix.
    fields = parse_body(event)
    name = fields.get("event", "")

    if not verify_signature(fields):
        log.warning("Signature refusée (événement=%s)", name)
        return http(401, "signature invalide")

    if name == "app_install":
        save_token(fields.get("organization_token", ""), fields.get("organization_id", ""))
        return http(200, "ok")

    if name in HANDLED_EVENTS:
        job = {k: fields.get(k, "") for k in ("event", "invoice_id", "booking_id", "organization_id")}
        lambda_client().invoke(
            FunctionName=context.function_name,
            InvocationType="Event",            # asynchrone : on répond à Optix sans attendre
            Payload=json.dumps({"pelican_job": job}).encode(),
        )
        log.info("Événement %s mis en file", name)

    return http(200, "ok")


def http(status, text, content_type="text/plain"):
    return {"statusCode": status,
            "headers": {"Content-Type": content_type, "Cache-Control": "no-store"},
            "body": text}


# ─────────────────────────────────────────────────────────────────────────────
# Lecture de l'horaire par les PC
# ─────────────────────────────────────────────────────────────────────────────

def pc_schedule(query):
    key = query.get("key", "")
    if not PC_READ_KEY or not hmac.compare_digest(key, PC_READ_KEY):
        return http(403, "clé invalide")
    station = slugify(query.get("station", ""))
    doc, _ = read_station(station)
    now = int(time.time())
    sessions = [
        {"booking_id": s["booking_id"], "start_ts": s["start_ts"], "end_ts": s["end_ts"],
         "first_name": s.get("first_name", "")}
        for s in doc["sessions"]
        if s.get("end_ts", 0) > now and s.get("start_ts", 0) < now + PC_HORIZON_SEC
    ]
    sessions.sort(key=lambda s: s["start_ts"])
    body = json.dumps({"station": station, "now": now, "sessions": sessions}, ensure_ascii=False)
    return http(200, body, "application/json; charset=utf-8")


# ─────────────────────────────────────────────────────────────────────────────
# Webhook : lecture et vérification
# ─────────────────────────────────────────────────────────────────────────────

def parse_body(event):
    """Optix envoie un POST en formulaire (x-www-form-urlencoded). On accepte aussi le JSON."""
    body = event.get("body") or ""
    if event.get("isBase64Encoded"):
        body = base64.b64decode(body).decode("utf-8", "replace")
    body = body.strip()
    if body.startswith("{"):
        try:
            return {k: str(v) for k, v in json.loads(body).items()}
        except ValueError:
            return {}
    return {k: v[0] for k, v in urllib.parse.parse_qs(body, keep_blank_values=True).items()}


def verify_signature(fields):
    """request_signature = sha1(client_id + secret + created_timestamp), selon la doc Optix."""
    client_id = fields.get("client_id", "")
    ts = fields.get("created_timestamp", "")
    received = fields.get("request_signature", "")
    if not (client_id and ts and received and OPTIX_CLIENT_SECRET):
        return False
    if OPTIX_CLIENT_ID and client_id != OPTIX_CLIENT_ID:
        return False
    # Pas de contrôle d'âge sur created_timestamp : pour member_booking_updated et
    # member_booking_cancelled, Optix y met l'heure de CRÉATION de la réservation
    # (parfois vieille de plusieurs jours), pas l'heure d'envoi du webhook.
    # Un contrôle d'âge rejetait donc toutes les modifications et annulations.
    if not ts.isdigit():
        return False
    expected = hashlib.sha1(f"{client_id}{OPTIX_CLIENT_SECRET}{ts}".encode()).hexdigest()
    return hmac.compare_digest(expected, received.lower())


# ─────────────────────────────────────────────────────────────────────────────
# Traitement des événements
# ─────────────────────────────────────────────────────────────────────────────

def process_job(job):
    event = job.get("event")
    if event == "new_member_booking":
        on_new_booking(job.get("booking_id", ""))
    elif event == "invoice_paid":
        on_invoice_paid(job.get("invoice_id", ""))
    elif event == "member_booking_cancelled":
        remove_booking_everywhere(job.get("booking_id", ""))
    elif event == "member_booking_updated":
        on_booking_updated(job.get("booking_id", ""))


def is_confirmed(booking):
    """Confirmée = rien à payer (forfait, crédits) ou toutes ses factures payées."""
    invoices = booking.get("invoices") or []
    return all(inv.get("is_paid") for inv in invoices)


def on_new_booking(booking_id):
    if not booking_id:
        return
    # Une réservation payante peut recevoir sa facture quelques secondes après sa création.
    # On attend avant de vérifier, pour ne pas prendre « pas encore de facture » pour « rien à payer ».
    time.sleep(NEW_BOOKING_WAIT_SEC)
    booking = gql(Q_BOOKING, {"id": str(booking_id)}).get("booking")
    if not booking:
        log.info("Réservation %s introuvable (annulée entre-temps ?)", booking_id)
        return
    if int(booking.get("end_timestamp") or 0) < time.time():
        return
    if not is_confirmed(booking):
        log.info("Réservation %s : facture à payer, ajoutée au paiement", booking_id)
        return
    station = upsert_session(booking)
    log.info("Réservation %s ajoutée à %s (%s)", booking_id, station,
             "déjà payée" if booking.get("invoices") else "forfait ou crédits")


def on_invoice_paid(invoice_id):
    if not invoice_id:
        return
    # La signature d'Optix ne couvre pas le contenu du webhook : on ne fait confiance
    # qu'à ce qu'Optix répond à notre propre requête.
    booking = find_booking_for_invoice(invoice_id)
    if booking is None:
        log.info("Facture %s : aucune réservation à venir liée (achat autre qu'une baie ?)", invoice_id)
        return
    if not is_confirmed(booking):
        log.warning("Facture %s : réservation pas entièrement payée chez Optix, ignorée", invoice_id)
        return
    station = upsert_session(booking)
    log.info("Réservation %s ajoutée à %s (facture %s payée)", booking["booking_id"], station, invoice_id)


def on_booking_updated(booking_id):
    """Heures ou baie modifiées : on déplace / ajuste la réservation si elle est dans un fichier."""
    if not booking_id:
        return
    found = find_session_anywhere(booking_id)
    if found is None:
        return  # pas encore confirmée : rien à faire
    old_station, _ = found
    booking = gql(Q_BOOKING, {"id": str(booking_id)}).get("booking")
    if not booking:
        remove_booking_everywhere(booking_id)
        return
    new_station = station_for(booking)
    if new_station != old_station:
        update_station(old_station, lambda doc: _remove(doc, booking_id))
    upsert_session(booking)
    log.info("Réservation %s mise à jour (%s)", booking_id, new_station)


def find_booking_for_invoice(invoice_id):
    data = gql(Q_UPCOMING_BOOKINGS, {"from": int(time.time()) - 6 * 3600})
    bookings = ((data.get("bookings") or {}).get("data")) or []
    for b in bookings:
        for inv in b.get("invoices") or []:
            if str(inv.get("invoice_id")) == str(invoice_id):
                return b
    return None


# ─────────────────────────────────────────────────────────────────────────────
# Fichiers des baies sur S3 : stations/<baie>.json
# ─────────────────────────────────────────────────────────────────────────────

def station_for(booking):
    res = booking.get("resource") or {}
    rid = str(res.get("resource_id", ""))
    if rid in BAY_MAP:
        return BAY_MAP[rid]
    return slugify(res.get("name") or f"ressource-{rid}")


def slugify(text):
    text = unicodedata.normalize("NFKD", text or "").encode("ascii", "ignore").decode()
    return re.sub(r"[^a-z0-9]+", "-", text.lower()).strip("-") or "inconnue"


def iso(ts):
    return datetime.fromtimestamp(int(ts), timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ")


def first_name(booking):
    name = ((booking.get("user") or {}).get("name") or "").strip()
    return name.split()[0] if name else ""


def upsert_session(booking):
    """Ajoute (ou met à jour) la réservation dans le fichier de sa baie. Idempotent :
    un même webhook reçu deux fois ne crée jamais de doublon. Retourne le nom de la baie."""
    station = station_for(booking)
    bid = str(booking["booking_id"])
    start, end = int(booking["start_timestamp"]), int(booking["end_timestamp"])
    entry = {"booking_id": bid, "start": iso(start), "end": iso(end),
             "start_ts": start, "end_ts": end, "first_name": first_name(booking)}

    def mutate(doc):
        sessions = doc["sessions"]
        for i, s in enumerate(sessions):
            if s["booking_id"] == bid:
                if s == entry:
                    return False  # rien n'a changé
                sessions[i] = entry
                break
        else:
            sessions.append(entry)
        sessions.sort(key=lambda s: s["start_ts"])
        return True

    update_station(station, mutate)
    return station


def _remove(doc, booking_id):
    before = len(doc["sessions"])
    doc["sessions"] = [s for s in doc["sessions"] if s["booking_id"] != str(booking_id)]
    return len(doc["sessions"]) != before


def list_stations():
    out = []
    pages = s3().get_paginator("list_objects_v2").paginate(Bucket=BUCKET, Prefix=STATIONS_PREFIX)
    for page in pages:
        for obj in page.get("Contents", []):
            key = obj["Key"]
            if key.endswith(".json"):
                out.append(key[len(STATIONS_PREFIX):-5])
    return out


def find_session_anywhere(booking_id):
    for station in list_stations():
        doc, _ = read_station(station)
        for s in doc["sessions"]:
            if s["booking_id"] == str(booking_id):
                return station, s
    return None


def remove_booking_everywhere(booking_id):
    if not booking_id:
        return
    for station in list_stations():
        update_station(station, lambda doc: _remove(doc, booking_id))
    log.info("Réservation %s retirée", booking_id)


def read_station(station):
    key = f"{STATIONS_PREFIX}{station}.json"
    try:
        obj = s3().get_object(Bucket=BUCKET, Key=key)
    except ClientError as e:
        if e.response.get("Error", {}).get("Code") in ("NoSuchKey", "404"):
            return {"station": station, "updated": None, "sessions": []}, None
        raise
    doc = json.loads(obj["Body"].read())
    doc.setdefault("sessions", [])
    return doc, obj.get("ETag")


def update_station(station, mutate, attempts=6):
    """Lecture → modification → écriture conditionnelle (If-Match). Si deux événements
    touchent la même baie au même instant, l'un des deux recommence : rien n'est perdu."""
    key = f"{STATIONS_PREFIX}{station}.json"
    for attempt in range(attempts):
        doc, etag = read_station(station)
        cutoff = time.time() - KEEP_PAST_SESSIONS_SEC
        pruned = [s for s in doc["sessions"] if s.get("end_ts", 0) >= cutoff]
        changed = len(pruned) != len(doc["sessions"])
        doc["sessions"] = pruned
        if mutate(doc):
            changed = True
        if not changed:
            return doc
        doc["station"] = station
        doc["updated"] = iso(time.time())
        body = json.dumps(doc, ensure_ascii=False, indent=2).encode("utf-8")
        cond = {"IfMatch": etag} if etag else {"IfNoneMatch": "*"}
        try:
            s3().put_object(Bucket=BUCKET, Key=key, Body=body,
                            ContentType="application/json", CacheControl="no-store", **cond)
            return doc
        except ParamValidationError:
            log.warning("Écriture conditionnelle S3 non supportée par ce boto3, écriture simple")
            s3().put_object(Bucket=BUCKET, Key=key, Body=body,
                            ContentType="application/json", CacheControl="no-store")
            return doc
        except ClientError as e:
            code = e.response.get("Error", {}).get("Code")
            if code in ("PreconditionFailed", "ConditionalRequestConflict", "412", "409"):
                time.sleep(0.1 * (attempt + 1))
                continue
            raise
    raise RuntimeError(f"Conflit d'écriture persistant sur {key}")


# ─────────────────────────────────────────────────────────────────────────────
# Appels à l'API Optix
# ─────────────────────────────────────────────────────────────────────────────

_token_cache = None


def save_token(token, organization_id):
    if not token:
        log.error("app_install reçu sans organization_token")
        return
    s3().put_object(
        Bucket=BUCKET, Key=TOKEN_KEY, ContentType="application/json",
        Body=json.dumps({"organization_token": token, "organization_id": organization_id,
                         "saved": iso(time.time())}).encode(),
    )
    log.info("Jeton d'organisation Optix sauvegardé (organisation %s)", organization_id)


def api_token():
    global _token_cache
    if OPTIX_API_TOKEN:
        return OPTIX_API_TOKEN
    if _token_cache is None:
        obj = s3().get_object(Bucket=BUCKET, Key=TOKEN_KEY)
        _token_cache = json.loads(obj["Body"].read())["organization_token"]
    return _token_cache


def gql(query, variables):
    req = urllib.request.Request(
        OPTIX_API_URL,
        data=json.dumps({"query": query, "variables": variables}).encode(),
        headers={"Content-Type": "application/json", "Authorization": f"Bearer {api_token()}"},
        method="POST",
    )
    with urllib.request.urlopen(req, timeout=15) as resp:
        payload = json.loads(resp.read())
    if payload.get("errors"):
        raise RuntimeError(f"Erreur GraphQL Optix : {payload['errors']}")
    return payload.get("data") or {}
