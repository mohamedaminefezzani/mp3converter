# Souti

Un convertisseur YouTube vers MP3 pour Windows, en français, avec une petite touche tunisienne dans le nom : « sout », le son.

## Installer

Téléchargez **Souti-win-Setup.exe** depuis la [dernière version](https://github.com/mohamedaminefezzani/mp3converter/releases/latest).
L'installation est propre à votre compte Windows. Le runtime .NET et les outils sont inclus.

Collez un lien par ligne, ajoutez-les à la file, choisissez le dossier et la qualité, puis cliquez sur **Convertir en MP3**.

- Liens youtube.com, www.youtube.com, m.youtube.com, music.youtube.com, youtu.be, Shorts et enregistrements de directs.
- Les timestamps et les paramètres de partage sont supprimés ; le fichier contient l'audio complet.
- Un lien vidéo avec une playlist ajoute uniquement la vidéo. Les playlists seules et les directs actifs sont ignorés.
- MP3 en 128, 192 ou 320 kbit/s, progression, annulation, reprise des échecs et filtrage des doublons.
- Miniature affichée à gauche de chaque vidéo, chargée en arrière-plan sans connexion à un compte.
- Le dossier par défaut est `Musique\Souti`. L’ancien chemin `Musique\AudioDrop` est migré automatiquement ; les dossiers personnalisés sont conservés. Si possible, le dossier existant est renommé avec ses fichiers, sans fusionner ni écraser un dossier Souti existant.
- Le dossier, la qualité et la préférence de mise à jour sont mémorisés.

## Quel service / quelle API ?

Souti n'utilise pas l'API officielle YouTube Data API. Aucune clé API n'est nécessaire.
L'application lance **yt-dlp** pour récupérer l'audio depuis YouTube, **Deno** pour les scripts nécessaires à l'extraction,
puis **FFmpeg** pour l'encodage MP3. Les mises à jour utilisent l'API publique GitHub Releases, sans jeton embarqué.
Souti ne lit pas la session du navigateur et n’utilise ni cookies ni identifiants de compte YouTube. Les vidéos sont téléchargées une par une ; chaque téléchargement nécessite plusieurs requêtes réseau.

## Mises à jour automatiques

La case **Automatiques** est activée par défaut. Une vérification a lieu au démarrage si la dernière remonte à plus de 24 heures,
puis toutes les six heures si l'application reste ouverte (avec le même délai minimal de 24 heures).
Le bouton **Vérifier** force une vérification.

- **Outils** : yt-dlp, Deno et FFmpeg sont récupérés depuis leurs publications officielles (FFmpeg via Gyan, référencé par ffmpeg.org).
  Les empreintes SHA-256 fournies par les éditeurs sont vérifiées. Une nouvelle génération complète est activée uniquement après validation.
  Les outils sont conservés dans `%LOCALAPPDATA%\Souti\tools`, sans droits administrateur.
- **Application** : Velopack recherche les versions stables de ce dépôt, télécharge la mise à jour et l'applique au prochain lancement.
  Aucune conversion n'est interrompue et aucun redémarrage n'est imposé.
- En cas de panne réseau ou de téléchargement invalide, la version précédente reste utilisable.
- Les outils inclus restent utilisables pendant le téléchargement des mises à jour. Aucune vérification ne démarre pendant un lot.
- Le premier rafraîchissement des outils peut télécharger environ 150 Mo. Les vérifications suivantes ne téléchargent que les outils modifiés.
- La version portable met ses outils à jour, mais **les mises à jour automatiques de l'application nécessitent la version Setup**.

## Développer

Visual Studio 2026 Community ou plus récent, avec la charge de travail **Développement Desktop .NET**, ou le SDK .NET 10.

```powershell
dotnet restore Souti.sln
dotnet build Souti.sln -c Release
powershell -NoProfile -ExecutionPolicy Bypass -File .\src\Souti\Setup-Tools.ps1
dotnet run --project .\src\Souti\Souti.csproj
```

Les outils sont aussi installés automatiquement au premier lancement si vous préférez ne pas lancer le script.

## Publier une nouvelle version

Le workflow `.github/workflows/release.yml` compile, vérifie et publie les paquets Velopack sur GitHub Releases.
Il utilise uniquement le `GITHUB_TOKEN` fourni par GitHub Actions, avec `contents: write`.

Après vos modifications et votre commit :

```powershell
git tag v1.2.0
git push origin main
git push origin v1.2.0
```

Le numéro du tag détermine la version publiée. Les postes installés avec Setup la recevront à leur prochaine vérification.
Ne réutilisez pas un numéro de version déjà publié. Conservez les assets `.nupkg` et `releases.win.json` dans les releases.
Le workflow peut aussi être déclenché manuellement avec un numéro de version.

## Limites

YouTube peut exiger une connexion ou une vérification anti-bot et peut modifier son fonctionnement.
Souti affiche l'échec et poursuit le lot. Il n'intègre pas de connexion à un compte ou de contournement des restrictions.
Le débit MP3 ne peut pas améliorer la qualité de la source. Les téléchargements partiels peuvent rester après annulation.
Téléchargez uniquement les contenus que vous êtes autorisé à utiliser et respectez les conditions du service.

L'application et son installateur ne sont pas signés avec un certificat de signature de code.
Les outils tiers ont leurs propres licences, fournies dans `tools/licenses`. Avant une redistribution commerciale ou élargie,
vérifiez notamment les obligations GPL de FFmpeg et les dépendances intégrées à yt-dlp.
