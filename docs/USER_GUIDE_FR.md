# Nexus ERP — Guide de l'Utilisateur & Manuel d'Utilisation

[العربية](USER_GUIDE_AR.md) | [Français](USER_GUIDE_FR.md) | [English](USER_GUIDE_EN.md)

---

## Table des Matières
1. [Présentation Générale & Prise en Main](#1-présentation-générale--prise-en-main)
   - [Introduction au Logiciel](#introduction-au-logiciel)
   - [Premier Lancement & Connexion à la Base de Données](#premier-lancement--connexion-à-la-base-de-données)
   - [Activation de la Licence & Période d'Essai](#activation-de-la-licence--période-dessai)
   - [Connexion Utilisateur & Sécurité](#connexion-utilisateur--sécurité)
   - [Changement de Langue (Français, Arabe, Anglais)](#changement-de-langue-français-arabe-anglais)
   - [Tour d'Horizon du Tableau de Bord](#tour-dhorizon-du-tableau-de-bord)
   - [Système d'Onglets Multiples & Raccourcis Globaux](#système-donglets-multiples--raccourcis-globaux)
2. [Point de Vente (Caisse) & Vente en Gros](#2-point-de-vente-caisse--vente-en-gros)
   - [Vue d'Ensemble de l'Écran de Vente](#vue-densemble-de-lécran-de-vente)
   - [Démarrage d'une Vente & Numérotation des Factures](#démarrage-dune-vente--numérotation-des-factures)
   - [Ajout d'Articles & Lecture par Code-Barres](#ajout-darticles--lecture-par-code-barres)
   - [Utilisation d'un Téléphone comme Douchette Code-Barres](#utilisation-dun-téléphone-comme-douchette-code-barres)
   - [Choix des Tarifs (Détail, Gros, Demi-Gros)](#choix-des-tarifs-détail-gros-demi-gros)
   - [Association d'un Client & Protection Plafond de Dette](#association-dun-client--protection-plafond-de-dette)
   - [Gestion du Panier (Quantités, Remises, Suppression)](#gestion-du-panier-quantités-remises-suppression)
   - [Validation de la Vente & Impression du Ticket](#validation-de-la-vente--impression-du-ticket)
   - [Tableau des Raccourcis Clavier Caisse](#tableau-des-raccourcis-clavier-caisse)
3. [Gestion du Stock & Produits](#3-gestion-du-stock--produits)
   - [Écran de Gestion du Stock](#écran-de-gestion-du-stock)
   - [Création d'un Nouveau Produit](#création-dun-nouveau-produit)
   - [Recherche Automatique d'Images & Optimisation](#recherche-automatique-dimages--optimisation)
   - [Gestion des Catégories, Marques et Unités](#gestion-des-catégories-marques-et-unités)
   - [Alertes de Seuil Minimum & Suivi des Péréquations](#alertes-de-seuil-minimum--suivi-des-péréquations)
   - [Impression des Étiquettes Code-Barres](#impression-des-étiquettes-code-barres)
   - [Historique des Mouvements par Article](#historique-des-mouvements-par-article)
   - [Importation & Exportation vers Excel](#importation--exportation-vers-excel)
4. [Inventaire Physique & Contrôle de Stock](#4-inventaire-physique--contrôle-de-stock)
   - [Ouverture d'une Session d'Inventaire](#ouverture-dune-session-dinventaire)
   - [Comptage Physique par Douchette ou Saisie](#comptage-physique-par-douchette-ou-saisie)
   - [Analyse des Écarts (Conforme, Manquant, Excédent)](#analyse-des-écarts-conforme-manquant-excédent)
   - [Clôture de Session & Régularisation Automatique](#clôture-de-session--régularisation-automatique)
5. [Clients, Fournisseurs & Gestion des Dettes](#5-clients-fournisseurs--gestion-des-dettes)
   - [Fiche Client & Données Fiscales (NIF, NIS, RC, ART, ICE)](#fiche-client--données-fiscales-nif-nis-rc-art-ice)
   - [Suivi des Crédits & Soldes Clients](#suivi-des-crédits--soldes-clients)
   - [Enregistrement des Versements & Règlements](#enregistrement-des-versements--règlements)
   - [Envoi Automatique de Rappel de Dette via WhatsApp](#envoi-automatique-de-rappel-de-dette-via-whatsapp)
   - [Génération & Impression du Relevé de Compte](#génération--impression-du-relevé-de-compte)
   - [Gestion des Fournisseurs & Dettes Fournisseurs](#gestion-des-fournisseurs--dettes-fournisseurs)
   - [Règlements Fournisseurs](#règlements-fournisseurs)
6. [Achats & Commandes Fournisseurs](#6-achats--commandes-fournisseurs)
   - [Enregistrement d'un Bon de Réception / Facture d'Achat](#enregistrement-dun-bon-de-réception--facture-dachat)
   - [Mise à Jour Automatique des Prix d'Achat et de Vente](#mise-à-jour-automatique-des-prix-dachat-et-de-vente)
   - [Création d'un Bon de Commande Fournisseur](#création-dun-bon-de-commande-fournisseur)
7. [Rapports & Statistiques Commerciales](#7-rapports--statistiques-commerciales)
   - [Rapports des Ventes & Chiffre d'Affaires](#rapports-des-ventes--chiffre-daffaires)
   - [Rapports des Achats & Dépenses](#rapports-des-achats--dépenses)
   - [Valorisation du Stock & Articles en Rupture](#valorisation-du-stock--articles-en-rupture)
   - [Grand Livre des Dettes Clients et Fournisseurs](#grand-livre-des-dettes-clients-et-fournisseurs)
   - [Exportation Excel & Impression de Rapports PDF](#exportation-excel--impression-de-rapports-pdf)
8. [Paramètres & Administration du Système](#8-paramètres--administration-du-système)
   - [Identité du Magasin & En-tête des Factures](#identité-du-magasin--en-tête-des-factures)
   - [Comptes Utilisateurs & Rôles d'Accès](#comptes-utilisateurs--rôles-daccès)
   - [Sécurité & Mot de Passe Administrateur](#sécurité--mot-de-passe-administrateur)
   - [Politique de Crédit & Plafond de Dette](#politique-de-crédit--plafond-de-dette)
   - [Configuration des Imprimantes (Ticket 80mm & Facture A4)](#configuration-des-imprimantes-ticket-80mm--facture-a4)
   - [Sauvegarde Manuelle, Sauvegarde Automatique & Restauration](#sauvegarde-manuelle-sauvegarde-automatique--restauration)
   - [Lecteur Code-Barres Mobile & Relais Cloud à Distance](#lecteur-code-barres-mobile--relais-cloud-à-distance)
   - [Rappels Spirituels (Notifications Dhikr)](#rappels-spirituels-notifications-dhikr)
   - [Assistance Technique à Distance en 1 Clic](#assistance-technique-à-distance-en-1-clic)
9. [Dépannage & Foire Aux Questions (FAQ)](#9-dépannage--foire-aux-questions-faq)
10. [Liste des Captures d'Écran à Insérer](#10-liste-des-captures-décran-à-insérer)

---

## 1. Présentation Générale & Prise en Main

### Introduction au Logiciel
**Nexus** est une solution complète et moderne de gestion commerciale, de caisse enregistreuse et de gestion de stocks, spécialement conçue pour les commerces de détail, supérettes, grossistes et distributeurs.

Nexus simplifie vos opérations quotidiennes :
- Enregistrement instantané des ventes avec lecture rapide des codes-barres.
- Gestion multi-tarifs (Prix de détail, Prix de gros, Prix demi-gros).
- Contrôle strict des stocks avec alertes automatiques de rupture.
- Maîtrise des dettes clients avec plafonds de sécurité et relances WhatsApp en un clic.
- Réception fluide des marchandises fournisseurs avec mise à jour automatique des prix.
- Impression professionnelle de tickets de caisse thermiques (80mm) et de factures A4.
- Sauvegardes automatiques en arrière-plan pour une sérénité totale.

![Écran d'Accueil Nexus](images/welcome_screen.png)

---

### Premier Lancement & Connexion à la Base de Données
Dès le premier lancement de Nexus, un assistant de configuration vous guide :

1. **Détection Automatique (Poste Unique) :** Sur l'écran de configuration, cliquez simplement sur l'icône de baguette magique (**Détection auto**). Le logiciel localise et connecte automatiquement votre base de données locale.
2. **Configuration Réseau (Poste Caisse vers Poste Serveur) :**
   - **Serveur :** Saisissez l'adresse IP de votre poste serveur principal (ex. `192.168.1.100`).
   - **Base de données :** Le chemin du fichier de données sur le serveur.
   - **Utilisateur & Mot de passe :** Renseignez vos accès autorisés.
3. **Tester la Connexion :** Cliquez sur **Tester la connexion**. Un voyant vert confirme que la liaison est établie avec succès.

> **Conseil :** Dans 99% des cas sur un ordinateur individuel, un simple clic sur **Détection auto** suffit pour démarrer immédiatement !

---

### Activation de la Licence & Période d'Essai
Nexus indique l'état de votre licence sur l'écran de démarrage ainsi que dans le coin supérieur droit de la fenêtre principale :

- **Version d'Essai :** Affiche `Essai : X jours restants`. Vous profitez de l'intégralité des fonctionnalités durant votre période d'évaluation.
- **Activation Nexus Pro :**
  1. Repérez votre **Code Machine** (identifiant unique de votre ordinateur).
  2. Cliquez sur le bouton **Copier** situé à côté du code machine et transmettez-le à votre distributeur agréé.
  3. Collez la clé d'activation reçue dans le champ **Clé d'activation** et cliquez sur **Activer**.
  4. Le badge se transforme instantanément en badge doré **Nexus Pro** orné d'une couronne.

![Fenêtre d'Activation de Licence](images/license_activation.png)

---

### Connexion Utilisateur & Sécurité
1. Saisissez votre **Nom d'utilisateur** et votre **Mot de passe**.
2. Cliquez sur l'**Œil** pour afficher ou masquer vos caractères.
3. Cochez **Se souvenir de moi** sur votre poste sécurisé pour un accès plus rapide.
4. Cliquez sur **Se connecter** (ou appuyez sur `Entrée`).

> **Avertissement :** Ne partagez jamais votre compte Administrateur avec des employés temporaires ou caissiers. Créez des comptes individuels avec des permissions adaptées.

---

### Changement de Langue (Français, Arabe, Anglais)
Nexus s'adapte instantanément à la langue de votre choix :
- **Français :** Interface de gauche à droite (LTR) conforme aux normes commerciales francophones.
- **العربية (Arabe) :** Interface complète de droite à gauche (RTL) adaptée à la terminologie commerciale locale.
- **English (Anglais) :** Interface de gauche à droite internationale.

**Pour changer de langue :**
1. Rendez-vous dans **Paramètres** (`Settings` / `الإعدادات`) dans la barre de navigation latérale.
2. Cliquez sur l'onglet **Système**.
3. Sélectionnez votre langue dans le menu déroulant. L'interface s'ajuste immédiatement.

---

### Tour d'Horizon du Tableau de Bord
Dès votre connexion, le **Tableau de bord** vous offre une vision panoramique de l'activité du magasin :

![Tableau de Bord Principal](images/dashboard_overview.png)

- **Indicateurs Clés de la Journée (KPIs) :**
  - **Ventes du jour (Bleu) :** Chiffre d'affaires total encaissé et nombre de ventes clôturées aujourd'hui.
  - **Clients & Fournisseurs actifs (Vert) :** Nombre total de partenaires commerciaux actifs.
  - **Alertes Stock (Rouge) :** Nombre d'articles ayant atteint ou franchi le seuil d'alerte critique.
  - **Créances Clients (Ambre) :** Montant total des dettes dues par vos clients.
- **Flux d'Activité Récente :** Journal chronologique des dernières opérations effectuées.
- **Actions Rapides (Volet Droit) :**
  - **Nouvelle Vente :** Ouvre immédiatement la caisse enregistreuse.
  - **Nouveau Client :** Enregistre une nouvelle fiche client.
  - **Nouveau Fournisseur :** Crée un profil fournisseur.
  - **Nouvel Achat :** Saisit un nouveau bon de livraison de marchandise.
- **Encadré Ruptures Imminentes :** Liste d'urgence des produits à commander immédiatement.

---

### Système d'Onglets Multiples & Raccourcis Globaux
Nexus intègre un système d'onglets façon navigateur web : vous pouvez travailler simultanément sur plusieurs fenêtres sans perdre votre vente en cours.

| Raccourci Clavier | Action | Description |
| :--- | :--- | :--- |
| `Ctrl + Tab` | Onglet Suivant | Basculer vers l'onglet ouvert suivant |
| `Ctrl + Shift + Tab` | Onglet Précédent | Basculer vers l'onglet ouvert précédent |
| `Ctrl + 1` à `Ctrl + 9` | Accès Direct | Aller directement à l'onglet n° 1 jusqu'à 9 |
| `Ctrl + W` | Fermer l'Onglet | Fermer l'onglet actif (le Tableau de bord reste toujours ouvert) |
| Bouton `+` | Nouvel Onglet | Ouvrir un nouvel espace de travail |

---

## 2. Point de Vente (Caisse) & Vente en Gros

### Vue d'Ensemble de l'Écran de Vente
Le module **Ventes & Caisse** (`WholesalePage`) est conçu pour une fluidité maximale lors des heures de forte affluence. Il s'articule en deux zones complémentaires :

1. **Catalogue Produits (À Gauche) :** Affichage visuel des articles avec photos, désignation, référence, prix et niveau de stock réel.
2. **Panier & Encaissement (À Droite) :** Lignes de vente, sélecteur de tarif, association client, calcul des remises, total à payer et impression.

![Écran de Caisse Enregistreuse](images/pos_overview.png)

---

### Démarrage d'une Vente & Numérotation des Factures
Chaque vente est dotée d'un numéro d'ordre unique et séquentiel généré automatiquement (ex. `20261123001`), clairement visible dans l'en-tête bleu.

---

### Ajout d'Articles & Lecture par Code-Barres
Trois manières très simples d'ajouter des articles au panier :

1. **Douchette / Lecteur Code-Barres USB :**
   - Assurez-vous que le mode scanner est actif (icône de code-barres dans la barre ou touche `F4`).
   - Scannez le code-barres de l'article. Il s'insère directement dans le panier. Scannez-le à nouveau pour incrémenter sa quantité.
2. **Recherche Clavier Rapide (`Ctrl + F`) :**
   - Appuyez sur `Ctrl + F` pour cibler la barre de recherche.
   - Tapez quelques lettres du nom, de la référence ou du code-barres.
   - Appuyez sur `Entrée` ou cliquez sur le bouton vert **(+)** de la fiche produit.
3. **Sélection Visuelle Directe :**
   - Parcourez le catalogue, filtrez par **Marque** (`F6`) ou **Catégorie** (`F8`), et cliquez sur **(+)**.

---

### Utilisation d'un Téléphone comme Douchette Code-Barres
Vous ne disposez pas d'un lecteur de code-barres filaire ou vous avez besoin de mobilité dans vos rayons ?
1. Dans Nexus, affichez le code QR du lecteur mobile (**Paramètres** > **Système** ou bouton **QR Code**).
2. Scannez le code QR avec l'appareil photo de votre smartphone (Android ou iPhone).
3. Ouvrez la page web dédiée : chaque scan effectué avec la caméra de votre téléphone envoie instantanément l'article dans la caisse Nexus via le réseau Wi-Fi local ou via le relais Cloud sécurisé !

---

### Choix des Tarifs (Détail, Gros, Demi-Gros)
Chaque produit peut comporter plusieurs paliers de prix :
- **Prix Détail :** Prix de vente public standard pour clients de passage.
- **Prix Gros :** Tarif avantageux réservé aux commerçants et achats en quantité.
- **Prix Demi-Gros :** Tarif intermédiaire pour volumes moyens.
- **Prix 4 :** Tarif personnalisé négocié.

Pour modifier le tarif de l'ensemble de la facture, choisissez simplement le palier dans le menu déroulant **Type de Prix** de l'en-tête. Tous les montants du panier se recalculent automatiquement.

---

### Association d'un Client & Protection Plafond de Dette
Par défaut, toute vente est affectée au **Client Passager**.

**Pour associer un client régulier :**
1. Cliquez sur **Sélectionner Client** (ou touche `F7`).
2. Recherchez le client par son nom ou son numéro de téléphone, puis validez.
3. Le nom du client ainsi que son encours actuel de dette s'affichent en haut de la caisse.

#### Sécurité Plafond de Dette Client
Si ce client possède un plafond de crédit autorisé (ex. maximum `50 000 DA`) :
- Si la vente en cours dépasse ce plafond, Nexus déclenche une alerte de protection.
- **Mode Avertissement :** Avertit le caissier en affichant l'écart pour lui demander confirmation.
- **Mode Blocage Strict :** Bloque la validation de la vente jusqu'à saisie du mot de passe Administrateur.

---

### Gestion du Panier (Quantités, Remises, Suppression)
Dans le volet de droite (Panier) :
- **Modifier les Quantités :** Cliquez sur **(+)** ou **(-)**, ou cliquez directement dans le champ numérique, tapez la quantité souhaitée (ex. `10`) et appuyez sur `Entrée`.
- **Supprimer un Article :** Cliquez sur l'icône de **Corbeille Rouge** pour retirer la ligne du panier.

---

### Validation de la Vente & Impression du Ticket
1. Vérifiez le **Total** affiché dans le grand encadré vert.
2. Activez l'interrupteur **Ticket** si vous souhaitez imprimer le ticket de caisse (ou appuyez sur `Ctrl + T`).
3. Choisissez l'imprimante dans la liste (ou touche `Ctrl + P`).
4. Cliquez sur **Valider** (ou appuyez sur `F5`).
5. Un badge vert de succès s'anime, le ticket thermique s'imprime, les quantités sont déduites du stock et la caisse est prête pour le client suivant.

> **Conseil :** Pour annuler une vente en cours et vider le panier à tout moment, appuyez sur `F2`.

---

### Tableau des Raccourcis Clavier Caisse

| Raccourci | Action | Rôle |
| :--- | :--- | :--- |
| `F2` | Annuler Vente | Réinitialise complètement le panier actuel |
| `F3` | Aperçu Ticket | Affiche un aperçu pour réimpression du ticket |
| `F4` | Mode Scanner | Active ou désactive le focus permanent de la douchette |
| `F5` | Valider Vente | Valide l'encaissement, déduit le stock et imprime |
| `F6` | Filtrer Marque | Ouvre le filtre rapide par marque / fabricant |
| `F7` | Choisir Client | Ouvre la liste de sélection des clients |
| `F8` | Filtrer Catégorie | Ouvre le filtre rapide par catégorie d'articles |
| `F9` | Actualiser | Recharge les données et stocks du catalogue |
| `Ctrl + T` | Activer Ticket | Active ou désactive l'impression automatique du ticket |
| `Ctrl + P` | Choix Imprimante | Déroule la liste des imprimantes installées |
| `Ctrl + F` | Recherche Produit | Place immédiatement le curseur dans le champ de recherche |

---

## 3. Gestion du Stock & Produits

### Écran de Gestion du Stock
Ouvrez le menu **Stock** > **Gestion du stock**. Vous disposez d'une vue intégrale sur tous vos articles en magasin et en réserve.

![Écran de Gestion du Stock](images/stock_management.png)

- **Bandeau Supérieur :** Indicateurs du nombre total d'articles, articles disponibles, produits en alerte stock minimum, et articles épuisés.
- **Filtres Rapides :** Tri instantané par marque, catégorie, ou état du stock (En stock / Stock faible / Épuisé).

---

### Création d'un Nouveau Produit
Cliquez sur le bouton vert **Ajouter** dans la barre d'outils pour ouvrir la fiche produit :

![Fiche Produit Nexus](images/product_dialog.png)

1. **Informations Générales :**
   - **Référence :** Votre code interne ou référence catalogue.
   - **Code-barres :** Scannez le code d'origine de l'emballage, ou cliquez sur **Générer (`Ctrl + G`)** pour créer un code-barres unique.
   - **Désignation :** Nom complet et clair du produit (ex. *Huile Moteur 5W40 5L*).
   - **Marque & Catégorie :** Choisissez parmi les listes existantes ou tapez un nouveau nom directement.
2. **Unités & Gestion des Seuils :**
   - **Unité :** Pièce, Carton, Paquet, Litre, Mètre, etc.
   - **Quantité :** Quantité initiale disponible.
   - **Stock Minimum :** Seuil critique d'alerte (ex. `5`). Dès que le stock descend à ce niveau, Nexus déclenche une notification visuelle.
3. **Tarification & TVA :**
   - **Prix d'Achat :** Votre prix de revient fournisseur.
   - **Prix de Gros :** Tarif vente en gros.
   - **Prix de Détail :** Prix de vente consommateur.
   - **TVA (%) :** Taux de taxe éventuel.
   - **Prix 3 & 4 :** Paliers tarifaires supplémentaires.
4. Cliquez sur **Enregistrer (`Ctrl + S`)**.

---

### Recherche Automatique d'Images & Optimisation
Une belle image facilite le repérage en caisse. Nexus propose un outil exclusif :
- **Recherche Automatique (`Ctrl + A`) :** Cliquez sur **Auto**. Le logiciel cherche sur internet l'image correspondant à la désignation de votre produit, la télécharge, la compresse au format idéal pour la caisse et l'enregistre sans aucun effort de votre part !
- **Choisir Image (`Ctrl + I`) :** Permet d'importer une photo depuis vos dossiers.

---

### Gestion des Catégories, Marques et Unités
- **Marques et Catégories :** Aucune configuration préalable fastidieuse. Tapez simplement une nouvelle marque ou catégorie lors de la saisie d'un produit, Nexus la mémorise automatiquement.
- **Unités de Mesure :** Cliquez sur **Unités** dans la barre du stock pour définir vos formats de vente (ex. *Boîte de 12*, *Sachet*, *Palette*).

---

### Alertes de Seuil Minimum & Suivi des Péréquations
- **Alerte de Stock Faible :** Dès qu'un article passe sous son seuil de sécurité, son compteur passe en rouge sur le Tableau de bord et dans la liste du stock.
- **Dates de Péremption :** Pour les commerces alimentaires ou pharmaceutiques, Nexus contrôle les dates limites et prévient la vente de tout lot périmé.

---

### Impression des Étiquettes Code-Barres
Cliquez sur **Générer Code-Barres** dans la barre du stock pour ouvrir l'outil d'impression :
- Créez des étiquettes adhésives pour vos rayons ou vos emballages.
- Affichez au choix le nom de l'article, son code-barres et son prix de vente.
- Compatible avec toutes les imprimantes d'étiquettes thermiques (Zebra, Xprinter, etc.) et feuilles autocollantes A4 standard.

---

### Historique des Mouvements par Article
Pour retracer l'origine d'un écart ou contrôler les ventes d'un article :
1. Sélectionnez le produit dans le tableau.
2. Cliquez sur **Historique**.
3. Nexus dresse le journal complet de tous les mouvements : ventes, arrivages fournisseurs, retours clients et régularisations d'inventaire avec date, heure et utilisateur responsable.

---

### Importation & Exportation vers Excel
- **Exportation Excel :** Cliquez sur **Exporter** pour télécharger l'intégralité de votre stock (quantités, valeurs d'achat et de vente) dans un fichier Excel `.xlsx`.
- **Impression du Stock :** Cliquez sur **Imprimer** pour générer un document d'inventaire prêt pour la comptabilité.

---

## 4. Inventaire Physique & Contrôle de Stock

Le module **Inventaire physique** (`InventairePage`) est l'outil indispensable pour réaliser vos comptages périodiques et vérifier l'exactitude réelle de votre stock.

![Inventaire Physique](images/stock_audit.png)

### Ouverture d'une Session d'Inventaire
1. Rendez-vous dans **Stock** > **Inventaire physique**.
2. Cliquez sur **Nouveau** (`btnNouveauInventaire`).
3. La session est lancée, le compteur indique `0 / X produits comptés`.

### Comptage Physique par Douchette ou Saisie
1. Parcourez vos étagères avec votre lecteur de code-barres (ou smartphone).
2. Scannez chaque article trouvé. Chaque scan incrémente le total compté.
3. Pour les produits en grande quantité, double-cliquez sur la ligne et saisissez directement le nombre dénombré (ex. `48`).

### Analyse des Écarts (Conforme, Manquant, Excédent)
Le tableau calcule immédiatement la situation pour chaque article :
- **Stock Théorique :** Quantité enregistrée dans le logiciel.
- **Quantité Comptée :** Quantité réellement constatée en magasin.
- **Écart :** 
  - Ligne verte : Stock parfaitement conforme.
  - Chiffre négatif rouge : Manquant (perte, casse ou vol).
  - Chiffre positif bleu : Excédent physique.

### Clôture de Session & Régularisation Automatique
1. Validez les écarts constatés avec le responsable du magasin.
2. Cliquez sur **Clôturer** (`btnSauvegarder`).
3. Nexus vous demande confirmation :
   > **Avertissement :** La clôture de cette session remplacera les stocks du logiciel par vos chiffres comptés.
4. Confirmez. Votre stock logiciel est instantanément mis à niveau avec la réalité de votre magasin !

---

## 5. Clients, Fournisseurs & Gestion des Dettes

### Fiche Client & Données Fiscales (NIF, NIS, RC, ART, ICE)
Accédez au menu **Clients** (`CustomersPage`) :

![Répertoire Clients](images/customers_overview.png)

- **Ajouter un Client :** Cliquez sur **Nouveau Client**.
- **Informations :** Nom/Raison sociale, Téléphone, Adresse, et Coordonnées Fiscales (NIF, NIS, RC, Article d'imposition, ICE) indispensables pour la facturation des entreprises.
- **Plafond de Crédit :** Montant maximal de dette autorisé pour ce client (ex. `100 000 DA`). Mettre `0` si non limité.

---

### Suivi des Crédits & Soldes Clients
L'en-tête du module récapitule vos finances clients globales :
- **Clients Actifs :** Nombre de clients enregistrés.
- **Total Crédit :** Volume total des achats réalisés à crédit.
- **Total Règlements :** Total des sommes encaissées.
- **Reste Dû :** Total absolu des dettes restant à percevoir.

En cliquant sur un client, sa fiche latérale s'affiche avec son téléphone, son historique de factures et son solde exact dû en surbrillance violette.

---

### Enregistrement des Versements & Règlements
Lorsqu'un client vient régler une partie ou la totalité de sa dette :
1. Sélectionnez le client dans la liste.
2. Cliquez sur **Versement** (`btnAddPayment`).
3. La fenêtre de versement s'ouvre :
   - Elle rappelle le reste dû actuel.
   - Saisissez le **Montant du versement** (ex. `20 000 DA`).
   - Ajoutez une note éventuelle (ex. *Espèces, Virement, Chèque N°...*).
4. Cliquez sur **Enregistrer**. Le solde du client diminue immédiatement et un reçu de versement est imprimé.

---

### Envoi Automatique de Rappel de Dette via WhatsApp
Relancez vos débiteurs sans perdre de temps :
1. Sélectionnez un client ayant une dette.
2. Cliquez sur le bouton vert **WhatsApp**.
3. Nexus génère automatiquement un message courtois et professionnel reprenant le nom du client, le nom de votre magasin et le solde exact restant dû.
4. WhatsApp s'ouvre avec le message prêt à être envoyé d'un simple clic !

---

### Génération & Impression du Relevé de Compte
Pour fournir une situation détaillée à votre client :
1. Sélectionnez le client et cliquez sur **Relevé** (`btnStatement`).
2. Nexus produit un document officiel comprenant :
   - La liste chronologique de toutes les factures émises.
   - La liste de tous les versements reçus.
   - Le solde net restant dû à ce jour.
3. Imprimez-le ou enregistrez-le en PDF pour l'envoyer au client.

---

### Gestion des Fournisseurs & Dettes Fournisseurs
Accédez aux fournisseurs via **Achats** > **Liste des fournisseurs** (`SuppliersPage`) :
- Enregistrez les coordonnées des distributeurs, contacts commerciaux et comptes bancaires.
- Suivez précisément vos dettes fournisseurs (sommes que vous devez régler pour les marchandises reçues).

### Règlements Fournisseurs
1. Sélectionnez le fournisseur.
2. Cliquez sur **Règlement**.
3. Indiquez le montant versé et le mode de règlement pour actualiser votre situation comptable.

---

## 6. Achats & Commandes Fournisseurs

### Enregistrement d'un Bon de Réception / Facture d'Achat
Dès l'arrivée d'une livraison de marchandises dans vos locaux :
1. Ouvrez **Achats** > **Gestion des achats** (`PurchaseDetailsPage`).
2. Cliquez sur **Nouvel Achat**.
3. Renseignez l'en-tête :
   - Choisissez le **Fournisseur**.
   - Indiquez le **N° de Bon ou Facture fournisseur**.
   - Date de réception.
4. **Ajout des Articles :**
   - Choisissez ou scannez les produits réceptionnés.
   - Saisissez la **Quantité reçue**.
   - Vérifiez ou mettez à jour le **Prix d'Achat unitaire**.
   - Ajustez si nécessaire vos **Prix de Vente Gros et Détail**.
5. Indiquez l'acompte éventuellement versé au livreur ; le solde est automatiquement porté au compte du fournisseur.
6. Cliquez sur **Enregistrer**.

![Enregistrement d'un Achat](images/purchase_dialog.png)

---

### Mise à Jour Automatique des Prix d'Achat et de Vente
À l'enregistrement de l'achat, Nexus effectue un travail complet en coulisse :
- Votre stock physique augmente immédiatement des quantités réceptionnées.
- Le prix de revient de l'article est actualisé.
- Vos marges sont préservées grâce à la mise à jour immédiate des prix de vente conseillés.

---

### Création d'un Bon de Commande Fournisseur
Avant même la livraison, préparez votre commande d'approvisionnement :
1. Ouvrez **Bon de commande** (`SupplierOrderPage`).
2. Choisissez le fournisseur désiré.
3. Cliquez sur **Ajouter les articles en alerte** : Nexus sélectionne automatiquement tous les articles de ce fournisseur dont le stock est faible !
4. Ajustez les quantités et imprimez votre bon de commande officiel à transmettre à votre représentant.

---

## 7. Rapports & Statistiques Commerciales

Le centre de rapports (`ReportsPage`) met à votre disposition des tableaux de bord clairs pour piloter votre rentabilité.

![Rapports Commerciaux](images/reports_overview.png)

### Rapports des Ventes & Chiffre d'Affaires
Dans **Rapports** > **Rapports Ventes** :
- **Filtres par Période :** Aujourd'hui, Hier, Cette semaine, Ce mois-ci, ou plage de dates sur mesure (**Du** / **Au**).
- **Filtre Client :** Analysez les achats d'un client spécifique ou de toute la clientèle.
- **Chiffres Clés :** Nombre total de factures, Chiffre d'affaires brut, Remises accordées et Montant net encaissé.
- **Consultation de Facture :** Double-cliquez sur n'importe quelle vente pour réafficher le détail de chaque article vendu, l'heure et le caissier.

---

### Rapports des Achats & Dépenses
Dans **Rapports** > **Rapports Achats** :
- Suivez l'ensemble de vos approvisionnements par période ou par fournisseur.
- Visualisez vos dépenses totales engagées pour l'achat de marchandise.

---

### Valorisation du Stock & Articles en Rupture
Dans **Rapports** > **Rapports Stock** :
- **Valeur Totale du Stock :** Calcule le capital total immobilisé dans votre magasin au prix d'achat, comparé à la valeur marchande projetée à la revente.
- **Rapport de Ruptures :** Exportez la liste de tous les articles épuisés pour préparer vos réapprovisionnements.

---

### Grand Livre des Dettes Clients et Fournisseurs
- Classement des clients débiteurs par ordre d'importance de dette.
- Détection des créances anciennes pour faciliter le recouvrement.

---

### Exportation Excel & Impression de Rapports PDF
Chaque écran de rapport permet deux actions rapides :
- **Aperçu / Imprimer :** Génère un document élégant avec l'en-tête de votre magasin, les totaux certifiés et une zone de signature.
- **Exporter :** Exporte les données brutes dans une feuille de calcul Excel pour votre comptable.

---

## 8. Paramètres & Administration du Système

Accédez à la configuration complète en cliquant sur **Paramètres** dans le menu latéral.

![Menu Paramètres](images/settings_overview.png)

### Identité du Magasin & En-tête des Factures
Dans l'onglet **Général** :
- **Nom du Magasin :** Imprimé en grand sur tous vos tickets et factures.
- **Téléphones & Adresse :** Coordonnées visibles par vos clients.
- **Informations Légales :** Registre du Commerce (RC), NIF, NIS, Article.
- **Logo :** Téléchargez l'image de votre logo pour personnaliser vos tickets thermiques et factures A4.

---

### Comptes Utilisateurs & Rôles d'Accès
Dans l'onglet **Utilisateurs**, gérez votre personnel en toute sécurité :

![Gestion des Droits Utilisateurs](images/user_permissions.png)

#### Matrice des Droits d'Accès

| Module / Permission | Administrateur | Gérant | Caissier | Comptable |
| :--- | :---: | :---: | :---: | :---: |
| Caisse & Ventes (`CanSell`) | Oui | Oui | Oui | Non |
| Achats & Factures Fournisseurs (`CanBuy`) | Oui | Oui | Non | Oui |
| Modification du Stock (`CanAccessStock`) | Oui | Oui | Non | Lecture seule |
| Gestion Clients & Dettes (`CanManageClients`) | Oui | Oui | Limité | Oui |
| Gestion Fournisseurs (`CanManageSuppliers`) | Oui | Oui | Non | Oui |
| Consultation des Rapports Financiers | Oui | Oui | Non | Oui |
| Paramètres & Sauvegardes Système | Oui | Non | Non | Non |

---

### Sécurité & Mot de Passe Administrateur
Dans l'onglet **Sécurité** :
- Définissez le mot de passe principal Administrateur.
- Configurez le **Code de dérogation caisse** permettant d'autoriser sur place une vente au-delà du plafond de dette d'un client ou d'annuler une opération protégée.

---

### Politique de Crédit & Plafond de Dette
Dans l'onglet **Finances** :
- Fixez un plafond de dette par défaut pour les nouveaux clients.
- Choisissez l'action en cas de dépassement :
  - `Avertissement simple` : Le caissier est informé et peut valider s'il connaît le client.
  - `Blocage avec mot de passe` : La caisse se bloque obligatoirement jusqu'à l'intervention du responsable.

---

### Configuration des Imprimantes (Ticket 80mm & Facture A4)
Dans l'onglet **Impression** :
- **Imprimante Ticket de Caisse :** Sélectionnez votre imprimante thermique 80mm ou 58mm par défaut.
- **Imprimante Factures A4 :** Sélectionnez votre imprimante laser ou jet d'encre pour les documents officiels et relevés.
- **Impression Automatique :** Cochez cette option pour que le ticket sorte dès que le caissier appuie sur Valider (`F5`) sans boîte de dialogue superflue.

---

### Sauvegarde Manuelle, Sauvegarde Automatique & Restauration
Vos données représentent la valeur de votre commerce :

#### Sauvegarde Automatique Toutes les 3 Heures
Nexus intègre un moteur de sauvegarde discret :
- Toutes les 3 heures d'utilisation, Nexus effectue une copie intégrale et horodatée de votre base de données.
- Vos données sont ainsi protégées contre les erreurs de manipulation.

#### Sauvegarde Manuelle sur Clé USB
Dans **Paramètres** > **Maintenance** :
1. Cliquez sur **Sauvegarder maintenant**.
2. Choisissez l'emplacement de destination (idéalement une **clé USB externe** ou un dossier synchronisé sur le Cloud).
3. Le fichier compressé est créé en quelques secondes.

> **Avertissement :** Gardez toujours une sauvegarde régulière sur une clé USB que vous conservez en dehors du magasin pour vous prémunir contre les pannes de disque dur ou le vol !

#### Restauration d'une Base de Données
En cas de changement d'ordinateur ou d'incident :
1. Dans l'onglet **Maintenance**, cliquez sur **Restaurer**.
2. Sélectionnez votre fichier de sauvegarde (`.fbk` ou `.fdb`).
3. Validez : Nexus vérifie l'intégrité de l'archive et restaure fidèlement toutes vos données.

---

### Lecteur Code-Barres Mobile & Relais Cloud à Distance
Dans **Paramètres** > **Système** :
- **Liaison Wi-Fi Locale :** Vos téléphones et caisses connectés au même réseau Wi-Fi communiquent sans aucun fil.
- **Relais Cloud 4G à Distance :** Si vous devez inventorier un dépôt distant ou si vos employés utilisent la 4G de leur smartphone, activez le relais Cloud pour scanner sans contrainte de réseau local.

---

### Rappels Spirituels (Notifications Dhikr)
Nexus intègre un module de rappel des invocations (*Adhkar*) :
- Des fenêtres discrètes s'affichent périodiquement avec de nobles invocations (*Subhan Allah, Al-Hamdulillah...*).
- Vous pouvez ajuster l'intervalle d'apparition ou désactiver cette fonction selon votre choix dans **Paramètres** > **Système**.

---

### Assistance Technique à Distance en 1 Clic
Un problème de configuration ou besoin d'une aide urgente ?
1. Sur l'écran de connexion ou l'onglet **À propos**, cliquez sur le bouton bleu **Assistance à distance (RustDesk)**.
2. Le logiciel de télémaintenance sécurisé démarre sans installation complexe.
3. Communiquez simplement votre identifiant affiché à votre technicien (Imad Slm via WhatsApp ou téléphone) pour une prise en main immédiate à distance !

---

## 9. Dépannage & Foire Aux Questions (FAQ)

### Q1 : L'imprimante ne sort pas de ticket lors de la validation.
- **Vérification Matérielle :** Assurez-vous que l'imprimante thermique est bien allumée, le rouleau de papier inséré dans le bon sens et le câble USB bien branché.
- **Interrupteur Ticket :** Vérifiez que le bouton **Ticket** en bas à droite de la caisse est bien activé en vert (`Ctrl + T`).
- **Choix de l'Imprimante :** Vérifiez que la bonne imprimante est sélectionnée dans le menu déroulant de la caisse ou dans **Paramètres > Impression**.

### Q2 : Message "Base de données déconnectée" au démarrage.
- Cliquez sur le bouton de baguette magique (**Détection auto**) sur l'écran d'accueil.
- Si vous êtes sur un poste caisse en réseau, vérifiez que le poste serveur principal est allumé et connecté au réseau local.
- Vérifiez que le pare-feu Windows du poste serveur autorise les connexions sur le port `3050`.

### Q3 : Un caissier ne peut pas accéder aux Menus Stock ou Rapports.
- C'est une sécurité normale : son compte ne dispose pas des droits nécessaires.
- Connectez-vous avec le compte Administrateur, allez dans **Paramètres > Utilisateurs**, modifiez la fiche du caissier et cochez les autorisations souhaitées (`CanAccessStock`, `CanSell`, etc.).

### Q4 : Le logiciel bloque la vente car le client a dépassé son plafond de dette.
- Si le client règle une partie de sa dette, enregistrez son paiement via **Clients > Versement**, puis reprenez la vente.
- Sinon, faites intervenir le gérant pour qu'il saisisse le mot de passe de dérogation administrateur.

### Q5 : Comment transférer Nexus sur un nouvel ordinateur ?
1. Sur l'ancien PC, allez dans **Paramètres > Maintenance**, cliquez sur **Sauvegarder maintenant** et copiez le fichier sur une clé USB.
2. Installez Nexus sur le nouvel ordinateur.
3. À l'écran d'accueil, cliquez sur **Restaurer**, sélectionnez le fichier présent sur votre clé USB et redémarrez l'application.

---

## 10. Liste des Captures d'Écran à Insérer

Pour personnaliser ce manuel avec vos propres captures d'écran, enregistrez les images dans le dossier `docs/images/` avec les noms suivants :

1. `images/welcome_screen.png` — Écran de connexion principal avec volet de contact et formulaire.
2. `images/license_activation.png` — Fenêtre d'activation avec le code machine et champ de clé.
3. `images/dashboard_overview.png` — Vue du Tableau de bord avec indicateurs colorés et actions rapides.
4. `images/pos_overview.png` — Écran complet de la Caisse / Vente en gros avec panier actif.
5. `images/stock_management.png` — Tableau de gestion du stock et compteurs d'état.
6. `images/product_dialog.png` — Fiche de création de produit avec photo et multi-tarifs.
7. `images/stock_audit.png` — Page de l'inventaire physique avec colonnes d'écarts.
8. `images/customers_overview.png` — Répertoire des clients et encadré de solde dû.
9. `images/purchase_dialog.png` — Saisie d'une réception d'achat fournisseur.
10. `images/reports_overview.png` — Centre de rapports des ventes avec filtres de date.
11. `images/settings_overview.png` — Page générale des paramètres et onglets latéraux.
12. `images/user_permissions.png` — Boîte de dialogue de gestion des rôles et droits d'accès.

---
*Nexus Système ERP Commercial & Point de Vente — Guide d'utilisation officiel.*
