# Le Pelican Club — Lambda « horaire des baies »

Cette Lambda tient à jour, pour chaque baie, la liste des réservations confirmées. Les PC des baies la lisent et se déverrouillent tout seuls pendant une réservation. Il n'y a **aucun code d'accès** : l'entrée dans la salle est gérée séparément.

| Événement Optix | Effet |
|---|---|
| `new_member_booking` | Réservation sans rien à payer (forfait, crédits) ou déjà payée : ajoutée après 20 s d'attente. Sinon, on attend le paiement. |
| `invoice_paid` | La réservation liée à la facture est ajoutée |
| `member_booking_updated` | Heures ou baie mises à jour |
| `member_booking_cancelled` | Réservation retirée |

Les PC lisent leur horaire par la même adresse web :
`GET https://<adresse-lambda>/?station=baie-1&key=<PC_READ_KEY>`

## Variables d'environnement

| Clé | Valeur |
|---|---|
| `BUCKET` | `pelican-club-baies` |
| `OPTIX_CLIENT_ID` | client_id de l'app Optix |
| `OPTIX_CLIENT_SECRET` | secret de l'app Optix |
| `OPTIX_API_TOKEN` | jeton d'organisation Optix (finit par « o ») |
| `PC_READ_KEY` | une longue clé au hasard, la même dans le `.ini` de chaque PC |

Les anciennes variables (`LOCAL_TZ`, `MESSAGE_FROM_USER_ID`, `MESSAGE_FROM_LOCATION_ID`, `EMAIL_FROM`, `EMAIL_REPLY_TO`, `SEND_APP_MESSAGE`, `FORCE_EMAIL_NOTIFICATION`) ne servent plus : tu peux les supprimer.

Optionnel : `BAY_MAP` pour imposer un nom de fichier par ressource, ex. `{"1234": "baie-1"}` (clé = `resource_id` Optix).

## Fichiers

| Fichier | Rôle |
|---|---|
| `lambda_function.py` | Le programme |
| `iam-policy.json` | Permissions du rôle de la Lambda (S3 + se rappeler elle-même) |
| `optix-app-settings.json` | Settings file de l'app Optix |

## Format d'un fichier de baie (`stations/baie-3.json`)

```json
{
  "station": "baie-3",
  "updated": "2026-10-15T12:00:00Z",
  "sessions": [
    { "booking_id": "13585410", "start": "2026-10-16T00:30:00Z", "end": "2026-10-16T01:30:00Z",
      "start_ts": 1792110600, "end_ts": 1792114200, "first_name": "Alexandre" }
  ]
}
```

Les réservations terminées depuis plus de 24 h sont retirées automatiquement.

## Bon à savoir

- **Sécurité :** la signature d'Optix ne couvre pas le contenu du webhook. La Lambda redemande donc toujours à Optix l'état réel de la réservation et de ses factures.
- **Doublons :** un webhook reçu deux fois ne crée jamais de doublon.
- **Événements simultanés :** deux modifications sur la même baie au même instant ne s'écrasent pas, grâce à l'écriture conditionnelle S3.
