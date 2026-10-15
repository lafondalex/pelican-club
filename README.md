# Le Pelican Club — verrouillage des baies

| Dossier / fichier | Rôle |
|---|---|
| `PellicanLock.exe` | L'application des PC de baie, déjà compilée |
| `PellicanLock.example.ini` | Modèle de configuration à copier en `PellicanLock.ini` sur chaque PC |
| `mettre-a-jour.bat` | Met le PC à jour depuis GitHub et relance l'exe |
| `Démo.bat` | Horaire fictif pour tester sans serveur |
| `src/` | Sources C# de l'exe |
| `lambda/` | Code AWS Lambda (horaire des baies, webhooks Optix) |

`PellicanLock.ini` n'est **jamais** dans Git : il est propre à chaque PC (baie, clé, NIP).

## Installer sur un PC de baie (une seule fois)

1. Installer **Git for Windows** : <https://git-scm.com/download/win>, options par défaut.
2. Ouvrir l'**Invite de commandes** et cloner le dépôt :
   ```
   git clone https://github.com/<compte>/<depot>.git C:\PelicanLock
   ```
   Si le dépôt est privé, Git demande une connexion : utilise un **jeton d'accès en lecture seule** (voir plus bas), pas ton compte complet.
3. Copier `C:\PelicanLock\PellicanLock.example.ini` en `C:\PelicanLock\PellicanLock.ini`, puis remplir `station`, `api`, `key` et `admin-pin`.
4. Clic droit sur `PellicanLock.exe` → **Propriétés** → cocher **Débloquer** si la case existe.
5. Lancer `PellicanLock.exe`.

## Publier une mise à jour (de chez toi)

1. Modifier le code dans `src/`.
2. Compiler : `dotnet build -c Release` dans `src/`.
3. Copier `src\bin\Release\net48\PellicanLock.exe` à la racine du dépôt (remplacer l'ancien).
4. `git commit -am "Correctif : …"` puis `git push`.

## Appliquer la mise à jour sur un PC (à distance)

1. Fermer l'écran de verrouillage : **Ctrl+Alt+Q** ou **5 clics rapides sur l'horloge**, puis le NIP.
2. Double-cliquer sur **`C:\PelicanLock\mettre-a-jour.bat`**.

Le script ferme l'exe s'il tourne encore, fait `git pull`, puis relance l'exe. Si le pull échoue, il affiche l'erreur et ne relance rien.

Fais la mise à jour quand la baie est libre : relancer l'exe pendant une réservation n'interrompt pas Trackman, mais le client voit l'écran se réafficher quelques secondes.

## Dépôt privé : accès en lecture seule pour les PC

Sur GitHub : **Settings → Developer settings → Personal access tokens → Fine-grained tokens → Generate new token**.
- **Repository access** : seulement ce dépôt.
- **Permissions** : *Contents* en **Read-only**.

Au premier `git clone` sur un PC, mets ton nom d'utilisateur GitHub et colle ce jeton comme mot de passe. Windows le garde en mémoire pour les prochains `git pull`. Avec ce jeton, un PC ne peut que lire ce dépôt : il ne peut rien modifier, et il n'a accès à rien d'autre.
