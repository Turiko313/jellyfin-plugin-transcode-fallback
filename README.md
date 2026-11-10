# Transcode Fallback pour Jellyfin 12.4

Plugin expérimental pour Jellyfin 12.4 et NVIDIA NVENC. Il intervient sur les nouvelles tentatives de lecture de Jellyfin Android TV, pour **tous les utilisateurs** par défaut.

## Comportement

1. Premier essai : comportement normal de Jellyfin, lecture directe possible.
2. Après une erreur, Android TV demande une nouvelle lecture avec `EnableDirectPlay=false` : réencodage vidéo complet HEVC NVENC et audio AAC, si le client annonce le HEVC et si le GPU peut l'encoder. Sinon, H.264 NVENC.
3. Après une autre erreur, Android TV désactive aussi `EnableDirectStream` : réencodage H.264 NVENC et AAC stéréo.

Les indicateurs de nouvelle tentative sont ceux de Jellyfin Android TV 0.19.10. Le plugin ne reçoit pas lui-même l'erreur du téléviseur : il adapte la nouvelle requête émise par l'application. Un autre client qui ne réessaie pas ne bénéficie pas automatiquement de cette reprise. La lecture de fichiers vidéo est couverte ; la télévision en direct et les ISO sont exclus de l'adaptation.

Le profil du client est cloné pour chaque requête. Les droits de l'utilisateur, les limites de débit et l'autorisation de transcoder restent contrôlés par Jellyfin. Les deux copies de flux sont désactivées pendant la reprise : un simple remux du fichier défaillant ne suffit plus.

## GPU obligatoire

Lorsque le plugin est actif, un décorateur du service de lancement FFmpeg refuse **tout encodage vidéo de lecture en continu non NVENC**, pour tous les clients. Les encodeurs autorisés sont `hevc_nvenc`, `h264_nvenc` et `av1_nvenc`. La copie des flux reste autorisée. Le traitement audio AAC peut utiliser le processeur.

Le plugin ne choisit jamais `libx265` ou `libx264`. Une commande logicielle est arrêtée avant le lancement de FFmpeg. Si NVENC devient indisponible, la lecture nécessitant un encodage vidéo échoue au lieu de basculer sur le CPU. Ce garde-fou ne couvre pas les tâches internes qui lancent FFmpeg en dehors du service de transcodage des lectures, comme certaines extractions d'images.

Au démarrage, après la détection de FFmpeg par Jellyfin, le plugin teste réellement `hevc_nvenc` puis `h264_nvenc` avec deux images générées, sans lire de film ni écrire de fichier. Une reprise exige un test réussi et les réglages NVENC actifs. Les résultats sont consignés avec le préfixe `TranscodeFallback`. Un échec du test exige un redémarrage après correction du GPU.

## Installation et réglages

Dans Tableau de bord → Extensions → Gérer les dépôts, ajouter le dépôt **Transcode Fallback** avec cette URL :

```text
https://raw.githubusercontent.com/Turiko313/jellyfin-plugin-transcode-fallback/main/manifest.json
```

Installer **Transcode Fallback** depuis le catalogue, puis redémarrer Jellyfin. Le serveur télécharge le paquet depuis les releases GitHub ; aucun accès SMB ou identifiant GitHub n'est nécessaire.

Installation manuelle possible : télécharger le ZIP de la release, extraire son contenu dans `plugins/Transcode Fallback_0.1.0.0`, puis redémarrer Jellyfin.

Dans Tableau de bord → Extensions → Transcode Fallback : laisser les utilisateurs et les appareils vides pour couvrir tous les comptes et toutes les TV. Conserver `Jellyfin Android TV` comme application. Le HEVC est prioritaire au premier réessai ; le dernier essai reste en H.264 pour la compatibilité.

La désactivation dans cette page supprime aussi le garde-fou NVENC. Pour désinstaller, utiliser le gestionnaire d'extensions puis redémarrer Jellyfin. Aucune vidéo n'est modifiée.

## Construction et validation

SDK .NET 10 ; dépendances officielles Jellyfin.Controller et Jellyfin.Model 12.4.0. Seule la DLL du plugin est distribuée, sans remplacer les DLL du serveur.

```powershell
dotnet test tests/Jellyfin.Plugin.TranscodeFallback.Tests/Jellyfin.Plugin.TranscodeFallback.Tests.csproj
dotnet build src/Jellyfin.Plugin.TranscodeFallback/Jellyfin.Plugin.TranscodeFallback.csproj -c Release
```

Les tests vérifient les reprises, les profils et droits préservés, la portée des comptes et clients, la liaison MVC des paramètres, le blocage des commandes logicielles avant FFmpeg et l'enregistrement du décorateur. Le DTO du test reproduit la forme publique du DTO Jellyfin v12.4 ; le serveur fournit son vrai DTO à l'exécution.

La vérification finale sur un appareil Android TV reste nécessaire : une reprise doit apparaître dans le journal du serveur, suivie d'une commande FFmpeg `hevc_nvenc` ou `h264_nvenc`, puis d'une lecture effective. Un succès des tests et des sondes GPU ne prouve pas à lui seul que le téléviseur lit le film.

## Sources du contrat

- [Reprises Android TV 0.19.10](https://github.com/jellyfin/jellyfin-androidtv/blob/v0.19.10/app/src/main/java/org/jellyfin/androidtv/ui/playback/PlaybackController.java)
- [Paramètres de lecture Android TV](https://github.com/jellyfin/jellyfin-androidtv/blob/v0.19.10/app/src/main/java/org/jellyfin/androidtv/ui/playback/PlaybackManager.kt)
- [Contrôleur PlaybackInfo Jellyfin v12.4](https://github.com/jellyfin/jellyfin/blob/v12.4/Jellyfin.Api/Controllers/MediaInfoController.cs)
- [Encodage NVIDIA Jellyfin](https://jellyfin.org/docs/general/post-install/transcoding/hardware-acceleration/nvidia/)
