import { memoryStore } from './memoryStore'
import { storeContract } from './storeContract'

storeContract('memoryStore', async () => {
  const phone = memoryStore()
  return () => phone
})
