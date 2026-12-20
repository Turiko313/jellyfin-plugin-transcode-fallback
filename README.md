# Transcode Fallback pour Jellyfin 12.4

Plugin expérimental pour Jellyfin 12.4 et NVIDIA NVENC. Il intervient sur les nouvelles tentatives de lecture de Jellyfin Android TV, pour **tous les utilisateurs** par défaut.

## Comportement

1. Premier essai : comportement normal de Jellyfin, lecture directe possible.
2. Après une erreur, Android TV envoie une nouvelle demande avec `EnableDirectPlay=false`. Le plugin privilégie HEVC NVENC avec audio AAC lorsque le profil et le GPU le permettent, puis H.264 NVENC avec AAC si cette combinaison est compatible.
3. Si Android TV désactive également `EnableDirectStream`, le plugin tente H.264 NVENC avec AAC sur deux canaux au maximum. Une limite mono reste prioritaire.

Les indicateurs de nouvelle tentative sont ceux de Jellyfin Android TV 0.19.10 et 0.20.2. Le plugin ne reçoit pas lui-même l'erreur du téléviseur : il adapte la nouvelle requête émise par l'application. Un autre client qui ne réessaie pas ne bénéficie pas automatiquement de cette reprise. La lecture de fichiers vidéo est couverte ; la télévision en direct et les ISO sont exclus de l'adaptation.

Depuis **0.2.2**, le filtre reconnaît `Jellyfin for Android TV` et `Jellyfin Android TV` comme deux noms de la même application. Les installations qui ont enregistré un seul de ces noms bénéficient automatiquement de la correction. Les autres noms doivent toujours correspondre exactement, sans distinction de casse.

Depuis **0.2.1**, une reprise ne sélectionne que les couples vidéo et AAC compatibles avec le profil de lecture, en tenant compte des exclusions explicites de codecs. Si aucun couple ne convient, le plugin laisse Jellyfin traiter la demande sans imposer de profil. Les options de codec vidéo contradictoires dans les commandes FFmpeg empêchent le changement de préréglage. Des options de format ou de segmentation HLS ambiguës empêchent la relance automatique.

Le profil du client est cloné pour chaque requête. Les droits de l'utilisateur, les limites de débit et l'autorisation de transcoder restent contrôlés par Jellyfin. Les deux copies de flux sont désactivées pendant la reprise : un simple remux du fichier défaillant ne suffit plus.

## Qualité P5 et repli progressif (version 0.2)

Le plugin pilote le préréglage des encodages vidéo NVENC : **P5 au départ**, puis **P4 → P3 → P2 → P1** si l'encodage ne tient pas le temps réel. Le débit, la définition, le codec et les réglages audio sont conservés lors d'un changement de préréglage. Ce pilotage remplace le préréglage global Jellyfin pour ces commandes NVENC ; il peut être désactivé dans la page du plugin.

La surveillance mesure le temps de vidéo encodé par seconde réelle sur des fenêtres d'au moins cinq secondes. Valeurs par défaut : dix secondes de démarrage ignorées, puis vitesse inférieure à **1,05×** pendant au moins **15 secondes**. La pause utilisateur et une avance d'encodage de vingt secondes ou plus réinitialisent la détection, pour ne pas confondre la limitation volontaire de Jellyfin avec un manque de puissance.

La relance automatique concerne les **fichiers vidéo en HLS MPEG-TS**, notamment le profil Android TV testé. Sous le verrou HLS de Jellyfin, le plugin attend que les requêtes en cours soient terminées, arrête le transcodage de cette session et fait nettoyer ses segments temporaires par Jellyfin. La prochaine requête HLS recrée FFmpeg au segment demandé avec le palier inférieur. Une brève coupure est possible. Aucune commande de lecture n'est envoyée à la TV : un utilisateur qui arrête sa lecture n'est pas relancé. Le palier reste abaissé pour cette session, y compris après un déplacement dans le film, et ne descend jamais sous P1.

Les flux fMP4 gardent le préréglage initial sans relance automatique : leur segment d'initialisation peut être mis en cache par le client. La télévision en direct et les flux progressifs sont également exclus de cette relance. À P1, un manque de puissance persistant reste possible ; aucun repli sur le CPU n'est effectué.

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

Pour installer manuellement la version 0.2.2, téléchargez [le ZIP du plugin](https://github.com/Turiko313/jellyfin-plugin-transcode-fallback/releases/download/v0.2.2/TranscodeFallback-0.2.2.zip), extrayez la DLL et `meta.json` dans `plugins/Transcode Fallback_0.2.2.0`, puis redémarrez Jellyfin en dehors des lectures en cours.

Dans Tableau de bord → Extensions → Transcode Fallback : laisser les utilisateurs et les appareils vides pour couvrir tous les comptes et toutes les TV. Conserver au moins un des deux noms Android TV. Le HEVC est prioritaire au premier réessai ; le dernier essai reste en H.264 pour la compatibilité.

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

- [Reprises Android TV 0.20.2](https://github.com/jellyfin/jellyfin-androidtv/blob/v0.20.2/app/src/main/java/org/jellyfin/androidtv/ui/playback/PlaybackController.java)
- [Reprises Android TV 0.19.10](https://github.com/jellyfin/jellyfin-androidtv/blob/v0.19.10/app/src/main/java/org/jellyfin/androidtv/ui/playback/PlaybackController.java)
- [Paramètres de lecture Android TV](https://github.com/jellyfin/jellyfin-androidtv/blob/v0.19.10/app/src/main/java/org/jellyfin/androidtv/ui/playback/PlaybackManager.kt)
- [Contrôleur PlaybackInfo Jellyfin v12.4](https://github.com/jellyfin/jellyfin/blob/v12.4/Jellyfin.Api/Controllers/MediaInfoController.cs)
- [Encodage NVIDIA Jellyfin](https://jellyfin.org/docs/general/post-install/transcoding/hardware-acceleration/nvidia/)
