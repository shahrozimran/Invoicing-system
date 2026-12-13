targetScope = 'resourceGroup'

@description('Globally unique name for the App Service application.')
param appName string
param location string = resourceGroup().location

@description('Existing subnet delegated to Microsoft.Web/serverFarms with access to private PostgreSQL.')
param integrationSubnetId string

@description('Existing user-assigned managed identity granted access to the database connection secret.')
param keyVaultReadIdentityId string

@description('Versionless Key Vault secret URI for the PostgreSQL runtime connection string.')
param databaseSecretUri string
param entraAuthority string
param entraTenantId string
param entraAudience string
param entraScope string = 'access_as_user'

resource plan 'Microsoft.Web/serverfarms@2024-04-01' = {
  name: '${appName}-plan'
  location: location
  kind: 'linux'
  sku: {
    name: 'B1'
    tier: 'Basic'
  }
  properties: {
    reserved: true
  }
}

resource app 'Microsoft.Web/sites@2024-04-01' = {
  name: appName
  location: location
  kind: 'app,linux'
  identity: {
    type: 'UserAssigned'
    userAssignedIdentities: {
      '${keyVaultReadIdentityId}': {}
    }
  }
  properties: {
    serverFarmId: plan.id
    virtualNetworkSubnetId: integrationSubnetId
    keyVaultReferenceIdentity: keyVaultReadIdentityId
    httpsOnly: true
    siteConfig: {
      linuxFxVersion: 'DOTNETCORE|10.0'
      alwaysOn: true
      ftpsState: 'Disabled'
      minTlsVersion: '1.2'
      healthCheckPath: '/health/ready'
      vnetRouteAllEnabled: true
      appSettings: [
        { name: 'ASPNETCORE_ENVIRONMENT', value: 'Production' }
        { name: 'DevelopmentLogin__Enabled', value: 'false' }
        { name: 'ConnectionStrings__Invoicing', value: '@Microsoft.KeyVault(SecretUri=${databaseSecretUri})' }
        { name: 'Entra__Authority', value: entraAuthority }
        { name: 'Entra__TenantId', value: entraTenantId }
        { name: 'Entra__Audience', value: entraAudience }
        { name: 'Entra__Scope', value: entraScope }
      ]
    }
  }
}

output apiHost string = app.properties.defaultHostName
