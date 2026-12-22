# Invoked by run.sh via the actual IDOneApi app, outside transactional fixtures.
require 'json'
abort 'Expected the disposable test database' unless Rails.env.test? &&
  ActiveRecord::Base.connection_db_config.database.match?(/\Aidone_followup_\d+_test\z/) &&
  Company.count.zero?

def insert(model, **attributes)
  date = Time.utc(2026, 1, 5, 12)
  model.insert_all!([attributes.merge(created_at: date, updated_at: date)]).rows.first.first
end

def seed_branch(name, folios, rate, currency)
  company = insert(Company, title: name)
  series = insert(Sales::Serie, company_id: company, title: 'DEMO')
  prices = insert(Portfolio::PriceList, company_id: company, currency_id: currency)
  client = insert(Portfolio::Client, company_id: company, title: 'Synthetic customer')
  credential = insert(Auth::Credential, company_id: company, email: "#{name}@example.test", status: :active)
  folios.each do |folio, uuids|
    invoice = insert(Sales::Invoice, company_id: company, folio: folio, status: :canceled,
                     portfolio_client_id: client, exchange_rate_id: rate, portfolio_price_list_id: prices,
                     sales_serie_id: series, total: 25)
    uuids.each do |n|
      insert(Fiscal::Cfdi, stampable_type: 'Sales::Invoice', stampable_id: invoice, company_id: company,
             uuid: format('10000000-0000-0000-0000-%012d', n), re: 'AAA010101AAA', rr: 'BBB010101BBB',
             total: '25', status: :cancellation_requested)
    end
  end
  token = Auth::Token.create!(tokenable: Auth::Credential.find(credential))
  ["/v1/companies/#{company}/invoices/cancellation_follow_up", { 'Authorization' => "Bearer #{token}" }]
end

def verify(session, branch, snapshot, rejected:, unconfirmed:)
  expected = { 'rejected' => rejected, 'unconfirmed' => unconfirmed, 'all' => rejected + unconfirmed }
  counts = { 'total' => expected['all'].size, 'unconfirmed' => unconfirmed.size, 'rejected' => rejected.size }
  # The badge requests zero rows; the tabs request a page of invoice details.
  [['all', 0], ['all', 10], ['unconfirmed', 10], ['rejected', 10]].each do |group, size|
    session.get(branch.first, headers: branch.last, params: { group: group, page_size: size })
    response = session.response
    raise "GET #{group} returned #{response.status}" unless response.successful?
    if (dir = ENV['FOLLOWUP_SNAPSHOT_DIR'])
      name = size.zero? ? 'badge' : group
      File.write(File.join(dir, "#{snapshot}-#{name}.json"), response.body)
    end
    result = JSON.parse(response.body)
    raise "Wrong badge counts: #{result.slice(*counts.keys)} expected #{counts}" unless result.slice(*counts.keys) == counts
    folios = result.fetch('rows').map { |invoice| invoice.fetch('folio').to_i }.sort
    wanted = size.zero? ? [] : expected.fetch(group).sort
    raise "#{group}: got #{folios}, expected #{wanted}" unless folios == wanted
  end
end

currency = insert(Currency, title: 'Peso', iso_title: 'MXN', principal: true)
rate = insert(ExchangeRate, currency_id: currency, exchange_rate: 1)
main = seed_branch('branch-a', { 101 => [1, 2], 102 => [3], 103 => [4] }, rate, currency)
other = seed_branch('branch-b', { 901 => [5] }, rate, currency)
session = ActionDispatch::Integration::Session.new(Rails.application)
session.get(other.first, headers: main.last)
raise 'Expected tenant isolation' unless session.response.forbidden?

# Each change below must originate in the production reconciliation logic.
phases = [
  { rejected: [], unconfirmed: [101, 102, 103] },
  { rejected: [101], unconfirmed: [103] },
  { rejected: [], unconfirmed: [101, 103] },
  { rejected: [], unconfirmed: [103] }
]
phases.each_with_index do |groups, day|
  if day.positive?
    system('dotnet', 'run', '--file', File.join(__dir__, 'SyncFixture.cs'), '--', day.to_s, exception: true)
  end
  verify(session, main, "day#{day}-main", **groups)
  verify(session, other, "day#{day}-other", rejected: [], unconfirmed: [901])
  puts "PASS day=#{day}, branch-a rejected=#{groups[:rejected]} unconfirmed=#{groups[:unconfirmed]}, branch-b unchanged"
end
